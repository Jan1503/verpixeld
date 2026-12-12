using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using verpixeld.Configuration;
using verpixeld.MediaPlayer.Audio;
using verpixeld.Walls;

namespace verpixeld.Tests;

public sealed class WallMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "migration-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private string Root => Path.Combine(_dir, "root");
    private string App => Path.Combine(_dir, "app");

    public WallMigrationTests()
    {
        Directory.CreateDirectory(App);
        Write("app/appsettings.json", """
            { // shipped
              "App": { "DisplayWidth": 256, "DisplayHeight": 128, "OutputMode": "simulation" },
              "Network": { "Host": "", "Port": 7777, "PanelId": "", "ColorBits": 14 },
              "WebServer": { "HttpPort": 5000 }, "Logging": {} }
            """);
        Write("app/appsettings.Docker.json", """{ "App": { "OutputMode": "network" }, "Network": { "TargetMbps": 60 } }""");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private void Write(string path, string text)
    {
        var file = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private WallList Run(params (string, string)[] variables)
    {
        var all = new Hashtable();
        foreach (var (name, value) in variables) all[name] = value;
        return WallMigration.Run(Root, App, "Docker", all, _log.Add);
    }

    private string Wall(string id, string path) => Path.Combine(Root, "Data", "Walls", id, path);
    private JsonNode Settings(string id) => JsonNode.Parse(File.ReadAllText(Wall(id, "Config/appsettings.json")))!;

    private Dictionary<string, string> Files() => Directory.GetFiles(Root, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(Root, f).Replace('\\', '/'), File.ReadAllText);

    private void OldInstallation()
    {
        Write("root/Config/appsettings.json", """
            { "App": { "DisplayWidth": 512 }, "Network": { "Panels": [ { "Host": "10.0.0.1" }, { "Host": "10.0.0.2", "X": 256 } ] },
              "PixTone": { "Host": "10.0.0.9", "Volume": 36, "Panels": [ { "Host": "10.0.0.9", "Name": "kitchen", "Enabled": true } ] },
              "WebServer": { "CertificatePassword": "x" } }
            """);
        Write("root/Config/appsettings.json.backup", "old");
        Write("root/Config/server.pfx", "cert");
        Write("root/Config/.share_key", "key");
        Write("root/Config/nightmode.json", "night");
        Write("root/Data/alarms.json", "alarms");
        Write("root/Data/Layouts/Evening.json", "{ \"Name\": \"Evening\" }");
        Write("root/Data/Extensions/Clock/Clock.dll", "dll");
        Write("root/Data/Fonts/a.bdf", "font");
    }

    [Fact]
    public void The_wall_of_the_host_becomes_one_like_the_others()
    {
        OldInstallation();
        Write("root/Data/Walls/walls.json", """{ "MainName": "Living room", "Walls": [ { "Id": "hall-way", "Name": "Hallway" } ] }""");
        Write("root/Data/Walls/hall-way/Config/appsettings.json", """{ "App": { "DisplayWidth": 384 } }""");
        var before = Files();

        var list = Run(("Network__Host", "10.0.0.7"), ("Network__PanelId", "12345"), ("Network__ColorBits", "12"),
            ("App__DisplayWidth", "300"), ("App__SimulationMode", "false"), ("PATH", "x"), ("Other__Secret", "y"));

        Assert.Equal("living-room", list.DefaultWall);
        Assert.Equal([
            new WallEntry("living-room", "Living room", HaNames.Original, true),
            new WallEntry("hall-way", "Hallway", HaNames.For("hall-way"))
        ], list.Walls);

        // everything from before is still there, unchanged
        var after = Files();
        foreach (var (name, text) in before) Assert.Equal(text, after[name]);

        Assert.Equal([
            "Config/.share_key", "Config/appsettings.json", "Config/nightmode.json", "Data/Layouts/Evening.json", "Data/alarms.json"
        ], after.Keys.Where(f => f.StartsWith("Data/Walls/living-room/")).Select(f => f["Data/Walls/living-room/".Length..])
            .Order(StringComparer.Ordinal));

        var s = Settings("living-room");
        Assert.Equal(512, (int)s["App"]!["DisplayWidth"]!);          // saved beats the environment
        Assert.Equal(128, (int)s["App"]!["DisplayHeight"]!);         // shipped
        Assert.Equal("network", (string?)s["App"]!["OutputMode"]);   // file of the environment
        Assert.False((bool)s["App"]!["SimulationMode"]!);
        Assert.Equal("10.0.0.7", (string?)s["Network"]!["Host"]);
        Assert.Equal("12345", (string?)s["Network"]!["PanelId"]);    // text stays text
        Assert.Equal(12, (int)s["Network"]!["ColorBits"]!);
        Assert.Null(s["WebServer"]);
        Assert.Null(s["PATH"]);
        Assert.Null(s["Other"]);

        // it loads as the options the wall uses, lists included
        var network = new ConfigurationBuilder().AddJsonFile(Wall("living-room", "Config/appsettings.json")).Build()
            .GetSection("Network").Get<NetworkOptions>()!;
        Assert.Equal(["10.0.0.1", "10.0.0.2"], network.StreamTargets().Select(t => t.Host));
        Assert.Equal("kitchen", Assert.Single(s["PixTone"].Deserialize<PixToneOutputService.PixToneOptions>()!.Panels!).Name);
    }

    [Fact]
    public void A_new_installation_gets_one_wall_from_the_environment()
    {
        var list = Run(("Network__Host", "10.0.0.7"));
        Assert.Equal(new WallEntry("wall-1", "Wall 1", HaNames.Original, true), Assert.Single(list.Walls));
        Assert.Equal("10.0.0.7", (string?)Settings("wall-1")["Network"]!["Host"]);
    }

    [Fact]
    public void It_happens_once()
    {
        OldInstallation();
        var first = Run();
        File.WriteAllText(Wall("wall-1", "Data/alarms.json"), "changed");
        _log.Clear();
        var second = Run(("Network__Host", "10.0.0.8"));
        Assert.Equal(first.Walls, second.Walls);
        Assert.Equal("changed", File.ReadAllText(Wall("wall-1", "Data/alarms.json")));
        Assert.Empty(_log);
    }

    [Theory]
    [InlineData("_new")]     // cut off while copying
    [InlineData("wall-1")]   // cut off before the list was written
    public void An_attempt_that_was_cut_off_starts_anew(string leftover)
    {
        OldInstallation();
        Write($"root/Data/Walls/{leftover}/Data/alarms.json", "half");
        Assert.Equal("wall-1", Run().DefaultWall);
        Assert.Equal("alarms", File.ReadAllText(Wall("wall-1", "Data/alarms.json")));
        Assert.False(Directory.Exists(Path.Combine(Root, "Data", "Walls", "_new")));
    }

    [Fact]
    public void Names_and_ids_do_not_collide()
    {
        Write("root/Data/Walls/walls.json",
            """{ "MainName": "Main wall", "Walls": [ { "Id": "wall-1", "Name": "Old" }, { "Id": "x", "Name": "Wall 1" }, { "Id": "../y", "Name": "Bad" } ] }""");
        Assert.Equal([("wall-1-2", "Wall 1 2"), ("wall-1", "Old"), ("x", "Wall 1")], Run().Walls.Select(w => (w.Id, w.Name)));
    }

    [Fact]
    public void A_damaged_list_is_not_overwritten()
    {
        Write("root/Config/orchestrator.json", "{ broken");
        Assert.Throws<JsonException>(() => Run());
        Assert.Equal("{ broken", File.ReadAllText(Path.Combine(Root, "Config", "orchestrator.json")));
    }

    /// <summary>The real program, started the way every wall is, on the folder the migration made.</summary>
    [Fact]
    public async Task The_former_wall_of_the_host_runs_as_a_wall_process()
    {
        OldInstallation();
        var entry = Run(("App__OutputMode", "simulation"), ("App__SimulationMode", "true")).Walls[0];
        var shared = Files().Where(f => !f.Key.StartsWith("Data/Walls/")).ToDictionary();
        var port = FreePort();

        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "verpixeld.dll"));
        info.ArgumentList.Add(WallProcess.Argument);
        using var process = Process.Start(info)!;
        var output = new System.Text.StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(
                new WallStart(entry.Id, "Küche", port, Root, entry.HomeAssistant, entry.LocalOutputs)));
            await process.StandardInput.FlushAsync();

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            JsonNode? status = null;
            for (var i = 0; i < 120 && status == null && !process.HasExited; i++)
            {
                try { status = await http.GetFromJsonAsync<JsonNode>("/api/status"); }
                catch (HttpRequestException) { await Task.Delay(500); }
            }
            lock (output) Assert.True(status != null, output.ToString());

            Assert.Equal("512x128", (string?)status!["data"]!["displayResolution"]);
            Assert.True((bool)status["data"]!["inContainer"]!);   // "restart" ends this process, not the machine
            var layouts = await http.GetStringAsync("/api/layout/saved");
            Assert.Contains("Evening", layouts);
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/walls")).StatusCode);

            process.StandardInput.Close();
            await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                await process.WaitForExitAsync();
            }
        }

        // nothing was written outside its own folder
        Assert.Equal(shared, Files().Where(f => !f.Key.StartsWith("Data/Walls/")).ToDictionary());
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
