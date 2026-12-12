using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace verpixeld.Walls;

/// <summary>
///     Runs every extra wall as its own verpixeld process and starts it again when it ends. The process ends by
///     itself when its standard input closes, so none is left behind if this host is killed.
/// </summary>
public sealed class WallHostService : IDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(6);

    private readonly WallStore _store;
    private readonly ILogger<WallHostService> _log;
    private readonly Dictionary<string, Runner> _runners = [];
    private readonly object _gate = new();
    private readonly HttpClient _probe = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
    private bool _stopped;

    public WallHostService(WallStore store, ILogger<WallHostService> log)
    {
        _store = store;
        _log = log;
    }

    public void StartAll()
    {
        foreach (var wall in _store.All) Start(wall);
    }

    public void Start(Wall wall)
    {
        lock (_gate)
        {
            if (_stopped || _runners.ContainsKey(wall.Id)) return;
            var runner = new Runner(wall);
            _runners[wall.Id] = runner;
            runner.Loop = Task.Run(() => RunAsync(runner));
        }
    }

    public async Task StopAsync(string id)
    {
        Runner? runner;
        lock (_gate)
            if (!_runners.Remove(id, out runner)) return;
        runner.Stop.Cancel();
        await runner.Loop.ConfigureAwait(false);
    }

    public async Task RestartAsync(Wall wall)
    {
        await StopAsync(wall.Id).ConfigureAwait(false);
        Start(wall);
    }

    /// <summary>Port of a wall that answers, or null.</summary>
    public int? PortOf(string id)
    {
        lock (_gate) return _runners.TryGetValue(id, out var r) && r.State == "running" ? r.Port : null;
    }

    public (string State, long MemoryMb, int Restarts) StatusOf(string id)
    {
        Runner? r;
        lock (_gate) _runners.TryGetValue(id, out r);
        if (r == null) return ("stopped", 0, 0);
        try
        {
            if (r.Process is not { } p) return (r.State, 0, r.Restarts);
            p.Refresh();
            return (r.State, p.WorkingSet64 >> 20, r.Restarts);
        }
        catch (InvalidOperationException)
        {
            return (r.State, 0, r.Restarts);   // it just ended
        }
    }

    private async Task RunAsync(Runner r)
    {
        var fast = 0;
        while (!r.Stop.IsCancellationRequested)
        {
            var started = Stopwatch.StartNew();
            try
            {
                r.State = "starting";
                r.Port = FreePort();
                using var process = Launch(r);
                r.Process = process;
                _log.LogInformation("{Name}: started (pid {Pid}, port {Port})", r.Wall.Name, process.Id, r.Port);
                var ended = process.WaitForExitAsync();
                await WaitUntilItAnswers(r, ended).ConfigureAwait(false);
                await Task.WhenAny(ended, Task.Delay(Timeout.Infinite, r.Stop.Token)).ConfigureAwait(false);
                if (r.Stop.IsCancellationRequested) await EndAsync(process, ended).ConfigureAwait(false);
                else if (process.ExitCode == 0) _log.LogInformation("{Name}: restarting", r.Wall.Name);
                else _log.LogWarning("{Name}: ended with code {Code}, starting it again", r.Wall.Name, process.ExitCode);
            }
            catch (Exception ex)
            {
                _log.LogError("{Name}: {Message}", r.Wall.Name, ex.Message);
            }
            finally
            {
                r.Process = null;
                r.State = "stopped";
            }

            if (r.Stop.IsCancellationRequested) return;
            r.Restarts++;
            fast = started.Elapsed < TimeSpan.FromMinutes(1) ? fast + 1 : 0;
            if (fast > 3) r.State = "failing";
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 1 << Math.Min(fast, 6))), r.Stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static Process Launch(Runner r)
    {
        var info = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath ?? throw new InvalidOperationException("cannot find the program file"),
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "verpixeld.dll"));
        info.ArgumentList.Add(WallProcess.Argument);

        var process = new Process { StartInfo = info };
        void Print(object _, DataReceivedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Console.WriteLine($"[{r.Wall.Name}] {e.Data}");
        }
        process.OutputDataReceived += Print;
        process.ErrorDataReceived += Print;
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var start = new WallStart(r.Wall.Id, r.Wall.Name, r.Port, AppContext.BaseDirectory, HaNames.For(r.Wall.Id), LocalOutputs: false);
        process.StandardInput.WriteLine(JsonSerializer.Serialize(start));   // plain ASCII, no encoding to agree on
        process.StandardInput.Flush();
        return process;
    }

    private async Task WaitUntilItAnswers(Runner r, Task ended)
    {
        for (var i = 0; i < 240 && !ended.IsCompleted && !r.Stop.IsCancellationRequested; i++)
        {
            try
            {
                using var answer = await _probe.GetAsync($"http://127.0.0.1:{r.Port}/test").ConfigureAwait(false);
                if (answer.IsSuccessStatusCode)
                {
                    r.State = "running";
                    return;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                // not up yet
            }
            await Task.Delay(500).ConfigureAwait(false);
        }
    }

    private async Task EndAsync(Process process, Task ended)
    {
        try { process.StandardInput.Close(); }
        catch (IOException) { }
        if (await Task.WhenAny(ended, Task.Delay(StopTimeout)).ConfigureAwait(false) == ended) return;
        _log.LogWarning("pid {Pid} did not stop in time, ending it", process.Id);
        process.Kill(entireProcessTree: true);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        List<Runner> all;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            all = [.. _runners.Values];
            _runners.Clear();
        }
        foreach (var r in all) r.Stop.Cancel();
        Task.WaitAll([.. all.Select(r => r.Loop)], StopTimeout + TimeSpan.FromSeconds(1));
        _probe.Dispose();
    }

    private sealed class Runner(Wall wall)
    {
        public Wall Wall { get; } = wall;
        public CancellationTokenSource Stop { get; } = new();
        public Task Loop = Task.CompletedTask;
        public volatile Process? Process;
        public volatile string State = "starting";
        public volatile int Port;
        public volatile int Restarts;
    }
}
