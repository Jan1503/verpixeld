using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;

namespace verpixeld.Services;

/// <summary>
///     Samples this wall process for a few seconds with the runtime's sample profiler (EventPipe, every ~1 ms per
///     managed thread) and tells where the CPU goes: per thread name and per method. A sample whose stack ends in
///     a wait (sleep, lock, semaphore, socket poll, idle thread pool) counts as idle; the rest as busy. Busy
///     samples per second / 10 = % of one thread. Native code without managed frames on top is counted under the
///     managed method that called it (Skia drawing under its caller, for example).
/// </summary>
public static class CpuProfiler
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    // Leaf frames that mean the thread is waiting, not working.
    private static readonly string[] IdleMarkers =
    [
        "WaitHandle", "WaitOne", "WaitNative", "WaitForSignal", "WaitCore", "Monitor.Wait", "Monitor.Enter",
        "Monitor.ReliableEnter", "Thread.Sleep", "SleepInternal", "LowLevelLifoSemaphore", "LowLevelMonitor",
        "SemaphoreSlim.Wait", "ManualResetEventSlim.Wait", "Socket.Poll", "SocketPal.Poll", "Interop+Sys.Poll",
        "Interop+Sys.WaitForSocketEvents", "Interop+Sys.Read", "Interop+Sys.Receive", "Interop+Sys.ReceiveMessage",
        "SocketAsyncEngine.EventLoop", "Interop+Sys.WaitPid", "clock_nanosleep", "Task.SpinThenBlockingWait",
        "Task.InternalWaitCore", "Thread.Join", "ThreadNative", "PortableThreadPool+GateThread", "ReadFile",
        "Interop+Sys.ReadStdin", "ConsolePal", "TimerQueue.TimerThread", "WaitSubsystem"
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
            using (var session = await client.StartEventPipeSessionAsync(providers, true, 256, ct).ConfigureAwait(false))
            {
                var copy = Task.Run(async () =>
                {
                    await using var fs = File.Create(file);
                    await session.EventStream.CopyToAsync(fs).ConfigureAwait(false);
                }, CancellationToken.None);
                try { await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false); }
                finally { await session.StopAsync(CancellationToken.None).ConfigureAwait(false); }
                await copy.ConfigureAwait(false);
            }

            foreach (var (tid, name) in ThreadNames()) threadNames.TryAdd(tid, name);
            etlx = TraceLog.CreateFromEventPipeDataFile(file);
            return Analyse(etlx, seconds, threadNames);
        }
        finally
        {
            TryDelete(file);
            if (etlx != null) TryDelete(etlx);
            Gate.Release();
        }
    }

    private static object Analyse(string etlx, int seconds, Dictionary<int, string> threadNames)
    {
        using var log = new TraceLog(etlx);
        long total = 0, busy = 0;
        var byThread = new Dictionary<string, long>();
        var leaf = new Dictionary<string, long>();
        var ours = new Dictionary<string, long>();
        var ourPath = new Dictionary<string, long>();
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

            if (frames.Count == 0 || IsIdle(frames)) continue;
            busy++;
            var thread = threadNames.TryGetValue(ev.ThreadID, out var tn) ? tn : "thread " + ev.ThreadID;
            Add(byThread, thread);
            Add(leaf, FirstManaged(frames));
            var own = frames.FindIndex(IsOurs);
            if (own >= 0)
            {
                Add(ours, frames[own]);
                // the outermost of our frames tells which feature it belongs to
                Add(ourPath, frames.FindLast(IsOurs)!);
            }
            else
            {
                Add(ours, "(framework / runtime only)");
            }
        }

        double Pct(long n) => Math.Round(n * 100.0 / (seconds * 1000.0), 1);
        object[] Top(Dictionary<string, long> d, int n) =>
            d.OrderByDescending(kv => kv.Value).Take(n).Select(kv => (object)new { name = kv.Key, percent = Pct(kv.Value) }).ToArray();

        return new
        {
            seconds,
            samples = total,
            busyPercent = Pct(busy),
            note = "percent = share of one thread; a thread counts as busy when its stack does not end in a wait",
            threads = Top(byThread, 15),
            entryPoints = Top(ourPath, 15),
            ownMethods = Top(ours, 20),
            leafMethods = Top(leaf, 20)
        };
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

    private static void Add(Dictionary<string, long> d, string key) =>
        d[key] = d.TryGetValue(key, out var n) ? n + 1 : 1;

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
