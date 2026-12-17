using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace verpixeld.Orchestrator;

/// <summary>
///     Runs every wall as its own process and starts it again when it ends. The process ends by itself when its
///     standard input closes, so none is left behind if the orchestrator is killed.
/// </summary>
[LogTag("WALLS")]
public sealed class WallProcesses : IPanelWalls, IDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan AskEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LendTimeout = TimeSpan.FromSeconds(2);   // short: the others wait for their list
    private const int SilentAfter = 5;

    private readonly WallStore _store;
    private readonly SharedStore _shared;
    private readonly InstallPaths _paths;
    private readonly string _program;
    private readonly LogService _output;
    private readonly ILogger<WallProcesses> _log;
    private readonly Dictionary<string, Runner> _runners = [];
    private readonly Lock _gate = new();
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
    private bool _stopped;

    /// <param name="program">verpixeld.Wall.dll</param>
    public WallProcesses(WallStore store, SharedStore shared, InstallPaths paths, string program, LogService output,
        ILogger<WallProcesses> log)
    {
        _store = store;
        _shared = shared;
        _paths = paths;
        _program = program;
        _output = output;
        _log = log;
    }

    /// <summary>The panels a wall has from the start (<see cref="PanelLender.ForStart" />).</summary>
    public Func<string, WallPanels> PanelsFor { get; set; } = _ => WallPanels.None;

    IReadOnlyList<string> IPanelWalls.Ids =>
        [.. _store.All.Select(w => w.Id).OrderByDescending(id => id == _store.Default?.Id)];

    string IPanelWalls.StateOf(string id) => StatusOf(id).State;

    bool IPanelWalls.HasProcess(string id)
    {
        lock (_gate) return _runners.TryGetValue(id, out var r) && r.Alive;
    }

    async Task<bool> IPanelWalls.LendAsync(string id, WallPanels panels)
    {
        Runner? r;
        lock (_gate) _runners.TryGetValue(id, out r);
        if (r == null) return false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(r.Stop.Token);
            limit.CancelAfter(LendTimeout);
            using var request = Internal(r, HttpMethod.Put, WallProcess.PanelsPath);
            request.Content = JsonContent.Create(panels);
            using var answer = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            return answer.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or UriFormatException)
        {
            return false;   // it is just starting, or hangs; the next round tries again
        }
    }

    public void StartAll()
    {
        if (!File.Exists(_program)) _log.LogError("{Program} is missing, no wall can start", _program);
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
        lock (_gate) return _runners.TryGetValue(id, out var r) && r.State is "running" or "silent" ? r!.Port : null;
    }

    /// <summary>starting, running, silent (does not answer), stopped or failing (keeps ending).</summary>
    public (string State, WallStatus? Status, long MemoryMb, int Restarts) StatusOf(string id)
    {
        Runner? r;
        lock (_gate) _runners.TryGetValue(id, out r);
        if (r == null) return ("stopped", null, 0, 0);
        long memory = 0;
        try
        {
            if (r.Process is { } p)
            {
                p.Refresh();
                memory = p.WorkingSet64 >> 20;
            }
        }
        catch (InvalidOperationException)
        {
            // it just ended
        }
        return (r.State, r.Status, memory, r.Restarts);
    }

    /// <summary>Something all walls need changed: tell every wall now instead of with the next round.</summary>
    public async Task ShareAsync()
    {
        List<Runner> all;
        lock (_gate) all = [.. _runners.Values];
        await Task.WhenAll(all.Where(r => r.State is "running" or "silent").Select(ShareAsync)).ConfigureAwait(false);
    }

    /// <summary>Switches or dims one wall, or every wall that runs. The ids of those that did not answer.</summary>
    public async Task<IReadOnlyList<string>> LightAsync(WallLight light, string? only = null)
    {
        List<Runner> all;
        lock (_gate) all = [.. _runners.Values.Where(r => only == null || r.Wall.Id == only)];
        var done = await Task.WhenAll(all.Select(async r =>
        {
            try
            {
                using var request = Internal(r, HttpMethod.Put, WallProcess.LightPath);
                request.Content = JsonContent.Create(light);
                using var answer = await _http.SendAsync(request, r.Stop.Token).ConfigureAwait(false);
                answer.EnsureSuccessStatusCode();
                r.Status = await answer.Content.ReadFromJsonAsync<WallStatus>(r.Stop.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or UriFormatException)
            {
                return false;
            }
        })).ConfigureAwait(false);
        return [.. all.Where((_, i) => !done[i]).Select(r => r.Wall.Id)];
    }

    /// <summary>
    ///     The default wall is reached without its name, as before there were several; so panels that know only
    ///     that form keep working.
    /// </summary>
    private WallShared SharedFor(Wall wall) => new(
        _store.Address is not { } address ? null : _store.Default?.Id == wall.Id ? address : $"{address}/wall/{wall.Id}",
        _shared.Current);

    private async Task ShareAsync(Runner r)
    {
        try
        {
            // One at a time, so an older state never arrives after a newer one.
            await r.Sharing.WaitAsync(r.Stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        try
        {
            var shared = SharedFor(r.Wall);
            if (shared == r.Told) return;
            using var request = Internal(r, HttpMethod.Put, WallProcess.SharedPath);
            request.Content = JsonContent.Create(shared);
            using var answer = await _http.SendAsync(request, r.Stop.Token).ConfigureAwait(false);
            if (answer.IsSuccessStatusCode) r.Told = shared;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            // the next round tries again
        }
        finally
        {
            r.Sharing.Release();
        }
    }

    private async Task AskAsync(Runner r)
    {
        try
        {
            using var request = Internal(r, HttpMethod.Get, WallProcess.StatusPath);
            using var answer = await _http.SendAsync(request, r.Stop.Token).ConfigureAwait(false);
            answer.EnsureSuccessStatusCode();
            r.Status = await answer.Content.ReadFromJsonAsync<WallStatus>(r.Stop.Token).ConfigureAwait(false);
            if (r.State == "silent") _log.LogInformation("{Name}: answers again", r.Wall.Name);
            r.Missed = 0;
            r.State = "running";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (r.Stop.IsCancellationRequested || ++r.Missed != SilentAfter) return;
            r.State = "silent";
            _log.LogWarning("{Name}: does not answer", r.Wall.Name);
        }
    }

    private static HttpRequestMessage Internal(Runner r, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{r.Port}{path}");
        request.Headers.Add(WallProcess.SecretHeader, r.Secret);
        return request;
    }

    private async Task RunAsync(Runner r)
    {
        var fast = 0;
        while (!r.Stop.IsCancellationRequested)
        {
            var started = Stopwatch.StartNew();
            try
            {
                r.State = fast > 3 ? "failing" : "starting";
                r.Port = FreePort();
                r.Alive = true;
                using var process = Launch(r);
                r.Process = process;
                _log.LogInformation("{Name}: started (pid {Pid}, port {Port})", r.Wall.Name, process.Id, r.Port);
                var ended = process.WaitForExitAsync();
                await WaitUntilItAnswers(r, ended).ConfigureAwait(false);
                while (!ended.IsCompleted && !r.Stop.IsCancellationRequested)
                {
                    await AskAsync(r).ConfigureAwait(false);
                    await ShareAsync(r).ConfigureAwait(false);
                    await Task.WhenAny(ended, Task.Delay(AskEvery, r.Stop.Token)).ConfigureAwait(false);
                }
                if (!ended.IsCompleted) await EndAsync(process, ended).ConfigureAwait(false);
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
                r.Alive = false;
                r.Status = null;
                r.Missed = 0;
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

    private Process Launch(Runner r)
    {
        var info = new ProcessStartInfo
        {
            FileName = DotnetProgram(),
            WorkingDirectory = Path.GetDirectoryName(_program)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add(_program);
        // The wall's CPU profiler (/api/diag/cpu-profile) needs the diagnostics socket (EventPipe), which the
        // Docker image turns off. Debugger and profiler attach stay off.
        info.Environment["DOTNET_EnableDiagnostics"] = "1";
        info.Environment["DOTNET_EnableDiagnostics_Debugger"] = "0";
        info.Environment["DOTNET_EnableDiagnostics_Profiler"] = "0";

        var process = new Process { StartInfo = info };
        void Print(object _, DataReceivedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) _output.Relay(r.Wall.Name, e.Data);
        }
        process.OutputDataReceived += Print;
        process.ErrorDataReceived += Print;
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        r.Secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        r.Told = SharedFor(r.Wall);
        var start = new WallStart(r.Wall.Id, r.Wall.Name, r.Port, _paths.Root, r.Wall.HomeAssistant, r.Wall.LocalOutputs, r.Secret, r.Told,
            PanelsFor(r.Wall.Id));
        process.StandardInput.WriteLine(JsonSerializer.Serialize(start));   // plain ASCII, no encoding to agree on
        process.StandardInput.Flush();
        return process;
    }

    /// <summary>The dotnet this process runs on: the runtime lies in {dotnet}/shared/Microsoft.NETCore.App/{version}.</summary>
    internal static string DotnetProgram()
    {
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var file = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", name));
        return File.Exists(file) ? file : "dotnet";
    }

    private async Task WaitUntilItAnswers(Runner r, Task ended)
    {
        for (var i = 0; i < 240 && !ended.IsCompleted && !r.Stop.IsCancellationRequested; i++)
        {
            try
            {
                using var answer = await _http.GetAsync($"http://127.0.0.1:{r.Port}/test", r.Stop.Token).ConfigureAwait(false);
                if (answer.IsSuccessStatusCode)
                {
                    r.State = "running";
                    return;
                }
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                // not up yet
            }
            await Task.WhenAny(ended, Task.Delay(250, r.Stop.Token)).ConfigureAwait(false);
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
        _http.Dispose();
    }

    private sealed class Runner(Wall wall)
    {
        public Wall Wall { get; } = wall;
        public CancellationTokenSource Stop { get; } = new();
        public SemaphoreSlim Sharing { get; } = new(1, 1);
        public Task Loop = Task.CompletedTask;
        public volatile Process? Process;
        public volatile bool Alive;   // from just before the process starts until it has ended
        public volatile string State = "starting";
        public volatile WallStatus? Status;
        public volatile WallShared? Told;
        public volatile string Secret = "";
        public volatile int Port;
        public volatile int Restarts;
        public int Missed;
    }
}
