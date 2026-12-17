using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;

namespace verpixeld.Services;

/// <summary>
///     Samples this wall process for a few seconds with the runtime's sample profiler (EventPipe, every ~1 ms per
///     managed thread) and tells where the CPU goes: per thread name and per method, in % of one thread.
///     The sampler also catches threads that sleep or wait, so on Linux the real run time of every thread is read
///     from /proc/self/task/*/schedstat every 20 ms, and each 20 ms slice of a thread's run time is shared out over
///     its samples in that slice that do not end in a known wait. Elsewhere a sample not ending in a wait counts
///     1 ms. Native code (Skia, sockets) is counted under the managed method that called it.
/// </summary>
public static class CpuProfiler
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private const int SliceMs = 20;

    // Frames near the top of a stack that mean the thread is waiting, not working.
    private static readonly string[] IdleMarkers =
    [
        "WaitHandle", "WaitOne", "WaitNative", "WaitForSignal", "WaitCore", "Monitor.Wait", "Monitor.Enter",
        "Monitor.ReliableEnter", "Thread.Sleep", "SleepInternal", "LowLevelLifoSemaphore", "LowLevelMonitor",
        "SemaphoreSlim.Wait", "ManualResetEventSlim.Wait", "Socket.Poll", "SocketPal.Poll", "Interop+Sys.Poll",
        "Interop+Sys.WaitForSocketEvents", "Interop+Sys.Read", "Interop+Sys.Receive", "Interop+Sys.ReceiveMessage",
        "SocketAsyncEngine.EventLoop", "Interop+Sys.WaitPid", "clock_nanosleep", "Task.SpinThenBlockingWait",
        "Task.InternalWaitCore", "Thread.Join", "ThreadNative", "PortableThreadPool+GateThread", "ReadFile",
        "Interop+Sys.ReadStdin", "ConsolePal", "TimerQueue.TimerThread", "WaitSubsystem",
        "PixPlane.Pacer.WaitUntil", "CanvasManagement.PreciseSleep.Until", "PixTone.PreciseSleep.Sleep"
    ];

    public static bool Busy => Gate.CurrentCount == 0;

    public static async Task<object> ProfileAsync(int seconds, CancellationToken ct)
    {
        if (!await Gate.WaitAsync(0, ct)) throw new InvalidOperationException("A profile is already running.");
        var file = Path.Combine(Path.GetTempPath(), $"verpixeld-profile-{Environment.ProcessId}-{Guid.NewGuid():N}.nettrace");
        string? etlx = null;
        try
        {
            var threadNames = ThreadNames();
            var client = new DiagnosticsClient(Environment.ProcessId);
            var providers = new[]
            {
                new EventPipeProvider("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational),
                new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x8 | 0x10 | 0x10000)   // loader, JIT, rundown names
            };
            RunTimes runTimes;
            using (var session = await client.StartEventPipeSessionAsync(providers, true, 256, ct).ConfigureAwait(false))
            {
                runTimes = new RunTimes();
                var copy = Task.Run(async () =>
                {
                    await using var fs = File.Create(file);
                    await session.EventStream.CopyToAsync(fs).ConfigureAwait(false);
                }, CancellationToken.None);
                try { await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false); }
                finally
                {
                    runTimes.Stop();
                    await session.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                await copy.ConfigureAwait(false);
            }

            foreach (var (tid, name) in ThreadNames()) threadNames.TryAdd(tid, name);
            etlx = TraceLog.CreateFromEventPipeDataFile(file);
            return Analyse(etlx, seconds, threadNames, runTimes);
        }
        finally
        {
            TryDelete(file);
            if (etlx != null) TryDelete(etlx);
            Gate.Release();
        }
    }

    private sealed record Sample(int Tid, bool Idle, string Leaf, string Own, string? Path);

    private static object Analyse(string etlx, int seconds, Dictionary<int, string> threadNames, RunTimes runTimes)
    {
        using var log = new TraceLog(etlx);
        long total = 0;
        var slices = new Dictionary<(int Tid, int Slice), List<Sample>>();
        var frames = new List<string>(64);

        foreach (var ev in log.Events)
        {
            if (ev.ProviderName != "Microsoft-DotNETCore-SampleProfiler") continue;
            total++;
            frames.Clear();
            for (var s = ev.CallStack(); s != null && frames.Count < 64; s = s.Caller)
            {
                var name = s.CodeAddress.FullMethodName;
                if (string.IsNullOrEmpty(name)) name = s.CodeAddress.ModuleName is { Length: > 0 } m ? m + "!?" : "?";
                frames.Add(name);
            }
            if (frames.Count == 0) continue;

            var own = frames.FindIndex(IsOurs);
            var sample = new Sample(ev.ThreadID, IsIdle(frames), FirstManaged(frames),
                own >= 0 ? frames[own] : "(framework / runtime only)", own >= 0 ? frames.FindLast(IsOurs) : null);
            var key = (ev.ThreadID, (int)(ev.TimeStampRelativeMSec / SliceMs));
            if (!slices.TryGetValue(key, out var list)) slices[key] = list = [];
            list.Add(sample);
        }

        var leaf = new Dictionary<string, double>();
        var ours = new Dictionary<string, double>();
        var paths = new Dictionary<string, double>();
        var byThread = new Dictionary<string, double>();
        var measured = runTimes.HasData;
        double busyMs = 0;
        foreach (var ((tid, slice), samples) in slices)
        {
            var working = samples.Where(x => !x.Idle).ToList();
            double each;
            if (measured)
            {
                var ms = runTimes.MsIn(tid, slice * SliceMs, (slice + 1) * SliceMs);
                if (ms <= 0) continue;
                if (working.Count == 0) working = samples;   // runs, but every sample looked like a wait
                each = ms / working.Count;
            }
            else
            {
                each = 1.0;
            }

            foreach (var x in working)
            {
                Add(leaf, x.Leaf, each);
                Add(ours, x.Own, each);
                if (x.Path != null) Add(paths, x.Path, each);
                if (!measured) Add(byThread, Name(threadNames, x.Tid), each);
                busyMs += each;
            }
        }

        if (measured)
        {
            busyMs = 0;
            foreach (var (tid, ms) in runTimes.Totals())
            {
                Add(byThread, Name(threadNames, tid), ms);
                busyMs += ms;
            }
        }

        double Pct(double ms) => Math.Round(ms * 100.0 / (seconds * 1000.0), 1);
        object[] Top(Dictionary<string, double> d, int n) =>
            d.Where(kv => Pct(kv.Value) >= 0.1).OrderByDescending(kv => kv.Value).Take(n)
                .Select(kv => (object)new { name = kv.Key, percent = Pct(kv.Value) }).ToArray();

        return new
        {
            seconds,
            samples = total,
            busyPercent = Pct(busyMs),
            measuredRunTime = measured,
            note = measured
                ? "percent = share of one thread; thread times are measured, method times are the measured time shared over the samples that were not waiting"
                : "percent = share of one thread, estimated from samples that do not end in a wait",
            threads = Top(byThread, 15),
            entryPoints = Top(paths, 15),
            ownMethods = Top(ours, 20),
            leafMethods = Top(leaf, 20)
        };
    }

    private static string Name(Dictionary<int, string> names, int tid) =>
        names.TryGetValue(tid, out var n) ? n : "thread " + tid;

    /// <summary>Run time of every thread (ns, from schedstat) read every slice while the profile runs. Linux only.</summary>
    private sealed class RunTimes
    {
        private readonly Dictionary<int, List<(double Ms, long Ns)>> _series = [];
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private readonly Thread? _thread;
        private volatile bool _stop;

        public RunTimes()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/proc/self/task/" + Environment.ProcessId + "/schedstat")) return;
            Read();
            _thread = new Thread(() =>
            {
                while (!_stop)
                {
                    Thread.Sleep(SliceMs);
                    Read();
                }
            }) { IsBackground = true, Name = "cpu-profile" };
            _thread.Start();
        }

        public bool HasData => _series.Count > 0;

        public void Stop()
        {
            _stop = true;
            _thread?.Join(1000);
            Read();
        }

        private void Read()
        {
            var at = _clock.Elapsed.TotalMilliseconds;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories("/proc/self/task"))
                {
                    try
                    {
                        if (!int.TryParse(System.IO.Path.GetFileName(dir), out var tid)) continue;
                        var text = File.ReadAllText(System.IO.Path.Combine(dir, "schedstat"));
                        var space = text.IndexOf(' ');
                        if (space <= 0 || !long.TryParse(text[..space], out var ns)) continue;
                        lock (_series)
                        {
                            if (!_series.TryGetValue(tid, out var list)) _series[tid] = list = [];
                            list.Add((at, ns));
                        }
                    }
                    catch (Exception) { }   // a thread that just ended
                }
            }
            catch (Exception) { }
        }

        /// <summary>Run time of <paramref name="tid" /> between two moments (ms since the start), interpolated.</summary>
        public double MsIn(int tid, double from, double to)
        {
            lock (_series)
            {
                if (!_series.TryGetValue(tid, out var list) || list.Count < 2) return 0;
                return (At(list, to) - At(list, from)) / 1_000_000.0;
            }
        }

        public IEnumerable<(int Tid, double Ms)> Totals()
        {
            lock (_series)
                return _series.Where(kv => kv.Value.Count >= 2)
                    .Select(kv => (kv.Key, (kv.Value[^1].Ns - kv.Value[0].Ns) / 1_000_000.0)).ToList();
        }

        private static double At(List<(double Ms, long Ns)> list, double ms)
        {
            if (ms <= list[0].Ms) return list[0].Ns;
            if (ms >= list[^1].Ms) return list[^1].Ns;
            var i = list.FindIndex(p => p.Ms >= ms);
            var (m0, n0) = list[i - 1];
            var (m1, n1) = list[i];
            return n0 + (n1 - n0) * (ms - m0) / Math.Max(0.001, m1 - m0);
        }
    }

    private static bool IsIdle(List<string> frames)
    {
        // the first few frames from the top decide: a wait called from anywhere is a wait
        for (var i = 0; i < Math.Min(frames.Count, 6); i++)
            foreach (var marker in IdleMarkers)
                if (frames[i].Contains(marker, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool IsOurs(string method) =>
        method.StartsWith("verpixeld", StringComparison.Ordinal) || method.StartsWith("CanvasManagement", StringComparison.Ordinal) ||
        method.StartsWith("PixPlane", StringComparison.Ordinal) || method.StartsWith("PixTone", StringComparison.Ordinal);

    private static string FirstManaged(List<string> frames) =>
        frames.FirstOrDefault(f => !f.EndsWith("!?", StringComparison.Ordinal) && f != "?") ?? frames[0];

    private static void Add(Dictionary<string, double> d, string key, double value) =>
        d[key] = d.TryGetValue(key, out var n) ? n + value : value;

    // OS thread id -> name (Linux: /proc/self/task/<tid>/comm, 15 characters).
    private static Dictionary<int, string> ThreadNames()
    {
        var names = new Dictionary<int, string>();
        if (!OperatingSystem.IsLinux()) return names;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc/self/task"))
            {
                try
                {
                    if (int.TryParse(Path.GetFileName(dir), out var tid))
                        names[tid] = File.ReadAllText(Path.Combine(dir, "comm")).Trim();
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
        return names;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception) { }
    }
}
