using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using verpixeld.Orchestrator;
using verpixeld.Tests.Baseline;

namespace verpixeld.Tests.Endpoints;

/// <summary>The real orchestrator with real wall processes in simulation, on an installation from before there were equal walls.</summary>
public sealed class OrchestratorTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "orchestrator-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(_dir, "root");
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        Write("app/appsettings.json", """
            { "App": { "OutputMode": "simulation", "SimulationMode": true, "DisplayWidth": 256, "DisplayHeight": 128 },
              "WebServer": { "HttpPort": 0, "HttpsPort": 0, "EnableHttps": true } }
            """);
        Write("root/Config/appsettings.json", """{ "App": { "DisplayWidth": 512 } }""");
        Write("root/Data/Layouts/Evening.json", "{ \"Name\": \"Evening\" }");
        Write("root/Data/Walls/walls.json", """{ "MainName": "Living room", "Walls": [ { "Id": "hallway", "Name": "Hallway" } ] }""");
        Write("root/Data/Walls/hallway/Config/appsettings.json",
            """{ "App": { "OutputMode": "simulation", "SimulationMode": true, "DisplayWidth": 384, "DisplayHeight": 192 } }""");
        Write("root/Data/radio_stations.json", """{ "Stations": [ { "Id": "one", "Name": "One", "Url": "http://192.0.2.1/1", "PlayCount": 3 } ] }""");
        Write("root/Data/Walls/hallway/Data/radio_stations.json",
            """{ "Stations": [ { "Id": "uno", "Name": "Uno", "Url": "http://192.0.2.1/1" }, { "Id": "two", "Name": "Two", "Url": "http://192.0.2.1/2" } ] }""");

        _app = OrchestratorApp.Create(new InstallPaths(Root), Path.Combine(_dir, "app"),
            Path.Combine(AppContext.BaseDirectory, "verpixeld.Wall.dll"), new LogService(), address: IPAddress.Loopback);
        await _app.StartAsync();
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(_app.Urls.First(u => u.StartsWith("http:"))) };
        _http.DefaultRequestHeaders.Add("X-Allow-HTTP", "1");
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        Directory.Delete(_dir, true);
    }

    private void Write(string path, string text)
    {
        var file = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private async Task<JsonNode> Get(string url) => (await _http.GetFromJsonAsync<JsonNode>(url))!;
    private async Task<JsonNode[]> Walls() => [.. (await Get("/api/walls"))["data"]!["walls"]!.AsArray().Select(w => w!)];
    private async Task<string?> Resolution(string prefix) => (string?)(await Get(prefix + "/api/status"))["data"]!["displayResolution"];

    private async Task Until(Func<Task<bool>> met, string what)
    {
        for (var i = 0; i < 240; i++)
        {
            if (await met()) return;
            await Task.Delay(250);
        }
        Assert.Fail($"{what} did not happen: {string.Join(" | ", _app.Services.GetRequiredService<LogService>().GetLatest().Entries.Select(e => e.Message))}");
    }

    private Task AllRun(int count) => Until(async () =>
        await Walls() is var walls && walls.Length == count && walls.All(w => (string?)w["state"] == "running" && w["output"] != null), $"{count} running wall(s)");

    [Fact]
    public async Task Walls_are_equal_and_one_answers_for_those_who_name_none()
    {
        await AllRun(2);
        var walls = await Walls();
        Assert.Equal([("living-room", true, 512), ("hallway", false, 384)],
            walls.Select(w => ((string)w["id"]!, (bool)w["default"]!, (int)w["width"]!)));

        // each one under its own address, with its own data
        Assert.Equal("512x128", await Resolution("/wall/living-room"));
        Assert.Equal("384x192", await Resolution("/wall/hallway"));
        Assert.Contains("Evening", await _http.GetStringAsync("/wall/living-room/api/layout/saved"));
        Assert.DoesNotContain("Evening", await _http.GetStringAsync("/wall/hallway/api/layout/saved"));

        // without a name: the default one, which can be changed while both run
        Assert.Equal("512x128", await Resolution(""));
        (await _http.PutAsync("/api/walls/hallway/default", null)).EnsureSuccessStatusCode();
        Assert.Equal("384x192", await Resolution(""));

        // pages
        Assert.Equal("/walls", (await _http.GetAsync("/")).Headers.Location?.ToString());
        Assert.Equal("/wall/hallway/", (await _http.GetAsync("/wall/hallway")).Headers.Location?.ToString());
        Assert.Contains("<html lang=\"en\" data-wall-name=\"Hallway\" data-default-wall>", await _http.GetStringAsync("/wall/hallway/"));
        Assert.Contains("data-wall-name=\"Living room\">", await _http.GetStringAsync("/wall/living-room/"));
        Assert.Equal("/walls", (await _http.GetAsync("/wall/nobody/")).Headers.Location?.ToString());
        Assert.Contains("overview", await _http.GetStringAsync("/walls"));
        Assert.Equal("no-cache", (await _http.GetAsync("/js/main.js")).Headers.CacheControl?.ToString());

        // what is the orchestrator's stays there, what is between it and a wall too
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/wall/hallway/api/walls")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/wall/nobody/api/status")).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/wall/hallway" + WallProcess.StatusPath);
        request.Headers.Add(WallProcess.SecretHeader, "guess");
        Assert.Equal(HttpStatusCode.NotFound, (await _http.SendAsync(request)).StatusCode);
        Assert.Equal(2, (await JsonNode.ParseAsync(await (await _http.GetAsync("/health")).Content.ReadAsStreamAsync()))!["walls"]!.AsArray().Count);
        Assert.Contains("[Hallway]", await _http.GetStringAsync("/api/system/logs?count=1000"));
        Assert.DoesNotContain("[Hallway]", await _http.GetStringAsync("/wall/hallway/api/logs?count=1000"));
    }

    [Fact]
    public async Task Remote_controls_know_the_host_and_follow_each_wall()
    {
        await AllRun(2);
        var host = (await Get("/api/walls"))["data"]!["host"]!;
        Assert.Equal(32, ((string)host["id"]!).Length);
        Assert.Contains((string)host["id"]!, await File.ReadAllTextAsync(Path.Combine(Root, "Config", "orchestrator.json")));
        Assert.StartsWith("20", (string)host["version"]!);
        Assert.True((int)host["api"]! >= 2);

        // What Home Assistant is told once somebody opened the page.
        var store = new WallStore(new InstallPaths(Root));
        if (store.Address == null) Assert.Null(HostAnnouncer.Message(store));
        store.SetAddress("https://wall.test:5001");
        var (topic, text) = HostAnnouncer.Message(store)!.Value;
        Assert.Equal($"verpixeld/host/{(string)host["id"]!}", topic);
        Assert.Equal("https://wall.test:5001", (string)JsonNode.Parse(text)!["url"]!);

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var stream = await _http.GetStreamAsync("/wall/hallway/api/state/events", cancel.Token);
        using var reader = new StreamReader(stream);
        async Task<int> Brightness()
        {
            while (true)
                if (await reader.ReadLineAsync(cancel.Token) is { } line && line.StartsWith("data: ", StringComparison.Ordinal))
                    return (int)JsonNode.Parse(line[6..])!["light"]!["brightness"]!;
        }
        await Brightness();
        (await _http.PostAsJsonAsync("/api/walls/hallway/light", new { on = true, brightness = 23 })).EnsureSuccessStatusCode();
        while (await Brightness() != 23) { }
    }

    [Fact]
    public async Task All_walls_are_switched_and_dimmed_at_once()
    {
        await AllRun(2);
        async Task<string[]> Light(object change)
        {
            (await _http.PostAsJsonAsync("/api/walls/light", change)).EnsureSuccessStatusCode();
            return [.. (await Walls()).Select(w => $"{w["light"]!["on"]} {w["light"]!["brightness"]} {w["light"]!["nightMode"]}")];
        }

        Assert.Equal(["true 40 false", "true 40 false"], await Light(new { brightness = 40 }));
        Assert.Equal(["false 40 false", "false 40 false"], await Light(new { on = false }));
        Assert.Equal(0, (int)(await Get("/wall/hallway/api/brightness/global"))["data"]!["percentage"]!);
        Assert.Equal(["true 40 false", "true 40 false"], await Light(new { on = true }));
        Assert.All(await Light(new { nightMode = true }), l => Assert.EndsWith("true", l));
        Assert.True((bool)(await Get("/wall/living-room/api/nightmode/config"))["data"]!["enabled"]!);

        Assert.False((bool)(await (await _http.PostAsJsonAsync("/api/walls/light", new { brightness = 0 })).Content.ReadFromJsonAsync<JsonNode>())!["success"]!);
        Assert.False((bool)(await (await _http.PostAsJsonAsync("/api/walls/light", new { })).Content.ReadFromJsonAsync<JsonNode>())!["success"]!);
    }

    [Fact]
    public async Task One_wall_is_switched_and_the_other_stays()
    {
        await AllRun(2);
        async Task<bool> Light(string wall, object change) =>
            (bool)(await (await _http.PostAsJsonAsync($"/api/walls/{wall}/light", change)).Content.ReadFromJsonAsync<JsonNode>())!["success"]!;

        Assert.True(await Light("hallway", new { on = false, brightness = 30 }));
        Assert.Equal(["living-room True", "hallway False"], (await Walls()).Select(w => $"{w["id"]} {(bool)w["light"]!["on"]!}"));
        Assert.True(await Light("hallway", new { on = true }));
        Assert.Equal(30, (int)(await Walls()).Single(w => (string?)w["id"] == "hallway")["light"]!["brightness"]!);
        Assert.False(await Light("nobody", new { on = true }));
        Assert.False(await Light("hallway", new { }));
    }

    [Fact]
    public async Task Walls_come_go_and_come_back()
    {
        await AllRun(2);
        var added = await (await _http.PostAsJsonAsync("/api/walls", new { name = "Kitchen" })).Content.ReadFromJsonAsync<JsonNode>();
        Assert.Equal("kitchen", (string?)added!["data"]!["id"]);
        await AllRun(3);

        // one that ends is started again, the others go on
        (await _http.PostAsync("/wall/kitchen/api/system/reboot", null)).EnsureSuccessStatusCode();
        await Until(async () => (int)(await Walls())[2]["restarts"]! == 1, "a restart");
        await AllRun(3);
        Assert.Equal([0, 0, 1], (await Walls()).Select(w => (int)w["restarts"]!));

        // the default one can go as well
        Assert.True((bool)(await (await _http.DeleteAsync("/api/walls/living-room")).Content.ReadFromJsonAsync<JsonNode>())!["success"]!);
        Assert.Equal("384x192", await Resolution(""));
        await _http.DeleteAsync("/api/walls/kitchen");
        Assert.Equal("/wall/hallway/", (await _http.GetAsync("/")).Headers.Location?.ToString());   // nothing to choose

        // none at all is fine too
        await _http.DeleteAsync("/api/walls/hallway");
        Assert.Empty(await Walls());
        Assert.Equal("/walls", (await _http.GetAsync("/")).Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/health")).StatusCode);
    }

    private async Task<string[]> Names(string prefix, string url, string list) =>
        [.. (await Get(prefix + url))[list]!.AsArray().Select(s => (string)s!["name"]!)];

    /// <summary>Changed through any wall, there on every wall when the answer arrives.</summary>
    [Fact]
    public async Task Walls_share_stations_shares_and_access()
    {
        await AllRun(2);
        string[] everywhere = ["", "/wall/living-room", "/wall/hallway"];
        async Task Everywhere(string url, string list, params string[] names)
        {
            foreach (var prefix in everywhere) Assert.Equal(names, await Names(prefix, url, list));
        }
        async Task<JsonNode> Send(HttpMethod method, string url, object? body = null)
        {
            using var request = new HttpRequestMessage(method, url) { Content = body == null ? null : JsonContent.Create(body) };
            using var answer = await _http.SendAsync(request);
            return (await answer.Content.ReadFromJsonAsync<JsonNode>())!;
        }

        // what the walls had on their own has come together, each one keeps its play counts
        await Everywhere("/api/radio/stations", "stations", "One", "Two");
        Assert.Equal(3, (int)(await Get("/api/radio/stations"))["stations"]![0]!["playCount"]!);
        Assert.Equal(0, (int)(await Get("/wall/hallway/api/radio/stations"))["stations"]![0]!["playCount"]!);

        var added = await Send(HttpMethod.Post, "/wall/hallway/api/radio/stations", new { name = "Three", url = "http://192.0.2.1/3" });
        var id = (string)added["station"]!["id"]!;
        await Everywhere("/api/radio/stations", "stations", "One", "Two", "Three");
        Assert.True((bool)(await Send(HttpMethod.Post, $"/api/radio/stations/{id}/move?delta=-5"))["success"]!);
        Assert.True((bool)(await Send(HttpMethod.Put, $"/api/radio/stations/{id}", new { name = "Drei" }))["success"]!);
        await Everywhere("/api/radio/stations", "stations", "Drei", "One", "Two");
        Assert.True((bool)(await Send(HttpMethod.Post, "/api/radio/stations/order", new { ids = new[] { "two" } }))["success"]!);
        Assert.True((bool)(await Send(HttpMethod.Delete, "/wall/living-room/api/radio/stations/one"))["success"]!);
        await Everywhere("/api/radio/stations", "stations", "Two", "Drei");
        Assert.False((bool)(await Send(HttpMethod.Post, "/api/radio/stations", new { name = "x", url = "ftp://x" }))["success"]!);
        Assert.False((bool)(await Send(HttpMethod.Delete, "/api/radio/stations/nobody"))["success"]!);

        var share = await Send(HttpMethod.Post, "/wall/hallway/api/network/shares",
            new { name = "Films", server = "10.0.0.8", sharePath = "films", username = "u", password = "top secret" });
        Assert.DoesNotContain("top secret", share.ToJsonString());
        await Everywhere("/api/network/shares", "shares", "Films");
        Assert.True((bool)(await Get("/wall/living-room/api/network/shares"))["shares"]![0]!["hasPassword"]!);

        await Send(HttpMethod.Post, "/api/ai/configure", new { provider = "openai", openAiApiKey = "k", openAiModel = "m" });
        await Send(HttpMethod.Put, "/api/homeassistant/access", new { enabled = false, baseUrl = "http://10.0.0.4:8123", token = "tok" });
        foreach (var prefix in everywhere)
        {
            Assert.Equal("openai", (string?)(await Get(prefix + "/api/ai/status"))["provider"]);
            Assert.Equal("http://10.0.0.4:8123", (string?)(await Get(prefix + "/api/settings/homeassistant"))["data"]!["baseUrl"]);
        }

        // a wall that comes later and one that starts again know it all, and no wall has written any of it down
        await _http.PostAsJsonAsync("/api/walls", new { name = "Kitchen" });
        await _http.PostAsync("/api/walls/hallway/restart", null);
        await AllRun(3);
        Assert.Equal(["Two", "Drei"], await Names("/wall/kitchen", "/api/radio/stations", "stations"));
        Assert.Equal(["Films"], await Names("/wall/hallway", "/api/network/shares", "shares"));
        foreach (var file in Directory.GetFiles(Path.Combine(Root, "Data", "Walls"), "*.json", SearchOption.AllDirectories))
        {
            var text = await File.ReadAllTextAsync(file);
            Assert.DoesNotContain("top secret", text);
            Assert.DoesNotContain("10.0.0.4", text);
            Assert.DoesNotContain("Drei", text);
        }
        Assert.DoesNotContain("top secret", await File.ReadAllTextAsync(Path.Combine(Root, "Config", "shared.json")));
    }

    /// <summary>A panel learns where to reach the API from its wall; the default one without its name, as ever.</summary>
    /// <summary>A browser has six connections per host over HTTP/1.1; every open page keeps one for its events.</summary>
    [Fact]
    public async Task Many_open_pages_share_one_connection()
    {
        await AllRun(2);
        var connections = 0;
        using var http = new HttpClient(new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
            PlaintextStreamFilter = (context, _) =>
            {
                Interlocked.Increment(ref connections);
                return ValueTask.FromResult(context.PlaintextStream);
            }
        })
        {
            BaseAddress = new Uri(_app.Urls.First(u => u.StartsWith("https:"))),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Timeout = TimeSpan.FromSeconds(20)
        };
        var streams = new List<Stream>();
        for (var i = 0; i < 12; i++) streams.Add(await http.GetStreamAsync("/wall/hallway/api/audio/events"));
        Assert.True((await http.GetAsync("/wall/hallway/api/status")).IsSuccessStatusCode);
        // A body has to get through as well.
        Assert.True((await http.PostAsJsonAsync("/api/walls/light", new { brightness = 40 })).IsSuccessStatusCode);
        Assert.Equal(1, connections);
        foreach (var stream in streams) stream.Dispose();
    }

    [Fact]
    public async Task The_address_people_use_is_kept()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/walls");
        request.Headers.Host = "10.0.0.3:5001";
        (await _http.SendAsync(request)).EnsureSuccessStatusCode();
        await _http.GetAsync("/walls");   // loopback means nothing to anybody else
        var list = JsonSerializer.Deserialize<JsonNode>(await File.ReadAllTextAsync(Path.Combine(Root, "Config", "orchestrator.json")))!;
        Assert.Equal("http://10.0.0.3:5001", (string?)list["Address"]);
    }

    [Fact]
    public void Every_route_is_still_there() => BaselineFile.Check("../Baseline/routes-orchestrator.txt", HostFixture.RoutesOf(_app));

    /// <summary>
    ///     A panel that knows nothing of walls changes from one to the other. What it is sent says which wall it
    ///     shows (<c>VAPI</c>), the sound and the doorbell do not care.
    /// </summary>
    [Fact]
    public async Task A_panel_changes_its_wall_without_knowing()
    {
        await using var panel = await FakePanel.StartAsync("127.0.0.2");
        using (var page = new HttpRequestMessage(HttpMethod.Get, "/wall/hallway/"))
        {
            page.Headers.Host = "wall.example:5001";   // from here on panels can be told where their wall is
            await _http.SendAsync(page);
        }
        await AllRun(2);
        async Task<JsonNode> Post(string url) => (await (await _http.PostAsync(url, null)).Content.ReadFromJsonAsync<JsonNode>())!;
        async Task Shows(string address, int from)
        {
            await Until(() => Task.FromResult(panel.Since(from).Any(p => p.Is("VAPI") && p.Text.Contains(address))), $"a message from {address}");
        }
        const string first = "http://wall.example:5001", second = "http://wall.example:5001/wall/hallway";

        // added at a wall, as programs do that know only this way
        var added = await Post("/api/audio/pixtone/panels?host=127.0.0.2");
        Assert.True((bool)added["success"]!);
        Assert.Equal(("living-room", false), ((string?)added["data"]![0]!["wall"], (bool)added["data"]![0]!["audio"]!));
        await Shows(first, 0);
        await Until(async () => (string?)(await Get("/api/panels"))["data"]![0]!["name"] == "Desk", "its name");
        Assert.True((bool)(await Post("/api/audio/output?sinkName=pixtone:127.0.0.2"))["success"]!);

        // by its name to the other wall; from the answer on the first one is silent
        var moved = await Post("/api/panels/desk/wall?id=hallway");
        var from = panel.Count;
        Assert.Equal(("hallway", "living-room", "hallway", true), ((string?)moved["data"]![0]!["wall"], (string?)moved["data"]![0]!["soundWall"],
            (string?)moved["data"]![0]!["shows"], (bool)moved["data"]![0]!["audio"]!));
        await Shows(second, from);
        await Task.Delay(1500);
        Assert.DoesNotContain(panel.Since(from), p => p.Is("VAPI") && !p.Text.Contains(second));
        Assert.Single(panel.Since(from).Where(p => p.Is("VPLY")).Select(p => p.Port).Distinct());

        // the sound still is the first wall's
        Assert.Contains("pixtone:127.0.0.2", await _http.GetStringAsync("/wall/living-room/api/audio/status"));
        Assert.DoesNotContain("pixtone:127.0.0.2", await _http.GetStringAsync("/wall/hallway/api/audio/status"));
        Assert.False((bool)(await Get("/wall/hallway/api/audio/pixtone/panels"))["data"]![0]!["audio"]!);

        // the doorbell rings there even when no wall runs at all
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/wall/hallway/api/panel/home/alert")).StatusCode);
        await _http.DeleteAsync("/api/walls/hallway");
        await _http.DeleteAsync("/api/walls/living-room");
        from = panel.Count;
        Assert.True((bool)(await Post("/api/panel/home/alert/test?kind=ring"))["success"]!);
        await Until(() => Task.FromResult(panel.Since(from).Any(p => p.Is("VALR") && p.Data[8] == 1)), "the doorbell");
        Assert.DoesNotContain(panel.Since(from), p => p.Is("VPLY"));

        Assert.False((bool)(await Post("/api/panels/nobody/wall?id=hallway"))["success"]!);
    }
}
