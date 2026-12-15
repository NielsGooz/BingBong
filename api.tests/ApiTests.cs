using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BingBong.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

/// <summary>The real API on a real SQLite file. Only the engine and the clock are stand-ins.</summary>
public sealed class Server(string data, DateTimeOffset? now = null) : WebApplicationFactory<Program>
{
    public FakeTimeProvider Clock { get; } = new(now ?? new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero));
    public ConcurrentQueue<JsonElement> Orders { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder web)
    {
        web.UseSetting("DATA", data);
        web.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(Clock);
            s.AddHttpClient("engine").ConfigurePrimaryHttpMessageHandler(() => new Engine(Orders));
        });
    }

    public HttpClient Visitor() => CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });

    private sealed class Engine(ConcurrentQueue<JsonElement> orders) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (request.Method != HttpMethod.Put) return new(HttpStatusCode.ServiceUnavailable);
            orders.Enqueue(await request.Content!.ReadFromJsonAsync<JsonElement>(stop));
            return new(HttpStatusCode.OK);
        }
    }
}

public sealed class ApiTests : IDisposable
{
    private const string Secret = "correct horse";
    private readonly string _data = Directory.CreateTempSubdirectory("bingbong").FullName;
    private readonly List<Server> _servers = [];

    private Server Start(DateTimeOffset? now = null)
    {
        _servers.Add(new(_data, now));
        return _servers[^1];
    }

    public void Dispose()
    {
        foreach (var s in _servers) s.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_data, true);
    }

    private static async Task<HttpClient> Admin(Server server)
    {
        var admin = server.Visitor();
        (await admin.PostAsJsonAsync("/api/setup", new { name = "Admin", password = Secret })).EnsureSuccessStatusCode();
        return admin;
    }

    private static async Task<(HttpClient Client, int Id)> Person(Server server, HttpClient admin, string name, params string[] permissions)
    {
        var made = await (await admin.PostAsJsonAsync("/api/users", new { name, password = Secret, permissions })).Content.ReadFromJsonAsync<JsonElement>();
        var client = server.Visitor();
        (await client.PostAsJsonAsync("/api/login", new { name, password = Secret })).EnsureSuccessStatusCode();
        return (client, made.GetProperty("id").GetInt32());
    }

    private static async Task<HttpStatusCode> Put(HttpClient c, string path, object body) => (await c.PutAsJsonAsync("/api/" + path, body)).StatusCode;
    private static RadioView Radio(Server s) => s.Services.GetRequiredService<Radio>().View;

    private static async Task Eventually(Func<bool> check)
    {
        for (var i = 0; i < 100 && !check(); i++) await Task.Delay(50);
        Assert.True(check());
    }

    [Fact]
    public async Task Setup_makes_one_admin_and_then_closes_for_good()
    {
        var server = Start();
        Assert.True((await server.Visitor().GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("setup").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await server.Visitor().PostAsJsonAsync("/api/setup", new { name = "A", password = "short" })).StatusCode);

        // Ten people press the button at the same moment.
        var all = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => server.Visitor().PostAsJsonAsync("/api/setup", new { name = $"P{i}", password = Secret })));
        Assert.Single(all, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Equal(9, all.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        Assert.False((await server.Visitor().GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("setup").GetBoolean());
    }

    [Fact]
    public async Task Every_command_is_refused_without_an_account_and_without_its_permission()
    {
        var server = Start();
        var admin = await Admin(server);
        var (nobody, _) = await Person(server, admin, "Nobody");
        string[] open = ["/api/health", "/api/session", "/api/setup", "/api/login", "/api/logout"];
        // Read from the running server, so a new command without a check fails this test.
        var commands = server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Path: "/" + e.RoutePattern.RawText!.Trim('/').Replace("{id:int}", "1").Replace("{name}", "x"), Method: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods[0]))
            .Where(e => e.Path.StartsWith("/api") && !open.Contains(e.Path)).ToArray();
        Assert.True(commands.Length >= 15, $"only {commands.Length} commands found");
        foreach (var (path, method) in commands)
        {
            HttpRequestMessage Ask() => new(new(method!), path) { Content = method is "GET" or "DELETE" ? null : Body(path) };
            Assert.True((await server.Visitor().SendAsync(Ask())).StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} is open to everyone");
            if (path != "/api/password") Assert.True((await nobody.SendAsync(Ask())).StatusCode == HttpStatusCode.Forbidden, $"{method} {path} needs no permission");
        }

        static JsonContent Body(string path) => path switch
        {
            "/api/radio/eq" or "/api/radio/presets/x" => JsonContent.Create(new { gains = new float[10] }),
            "/api/radio/slots" => JsonContent.Create(new { slots = Array.Empty<object>(), version = 1 }),
            "/api/radio/stations" => JsonContent.Create(new { stations = Array.Empty<object>(), version = 1 }),
            _ => JsonContent.Create(new { paused = true, volume = 0, id = "npo1", on = true, url = "https://x", name = "x", password = "x", blocked = false, current = "x", next = "x" }),
        };
    }

    [Fact]
    public async Task Each_permission_opens_only_its_own_commands()
    {
        var server = Start();
        var admin = await Admin(server);
        var (music, _) = await Person(server, admin, "Music", "music");
        var (sound, _) = await Person(server, admin, "Sound", "sound");
        var (plan, _) = await Person(server, admin, "Plan", "plan");
        (string Path, object Body, HttpClient Who)[] cases =
        [
            ("radio/paused", new { paused = true }, music), ("radio/volume", new { volume = 0.4 }, music), ("radio/station", new { id = "npo1" }, music),
            ("radio/eq", new { gains = new float[10] }, sound), ("radio/presets/Mine", new { gains = new float[10] }, sound),
            ("radio/plan", new { on = false }, plan), ("radio/slots", new { slots = Array.Empty<object>(), version = 1 }, plan),
        ];
        foreach (var (path, body, who) in cases)
            foreach (var c in new[] { music, sound, plan })
                Assert.Equal(c == who ? HttpStatusCode.OK : HttpStatusCode.Forbidden, await Put(c, path, body));
    }

    [Fact]
    public async Task Taking_a_permission_away_or_blocking_works_on_open_sessions()
    {
        var server = Start();
        var admin = await Admin(server);
        var (bob, id) = await Person(server, admin, "Bob", "music");
        Assert.Equal(HttpStatusCode.OK, await Put(bob, "radio/volume", new { volume = 0.5 }));
        Assert.Equal(HttpStatusCode.OK, await Put(admin, $"users/{id}", new { permissions = new[] { "sound" }, blocked = false }));
        Assert.Equal(HttpStatusCode.Forbidden, await Put(bob, "radio/volume", new { volume = 0.5 }));
        Assert.Equal(HttpStatusCode.OK, await Put(admin, $"users/{id}", new { permissions = new[] { "sound" }, blocked = true }));
        Assert.Equal(HttpStatusCode.Unauthorized, await Put(bob, "radio/eq", new { gains = new float[10] }));
        Assert.Equal(HttpStatusCode.Forbidden, (await server.Visitor().PostAsJsonAsync("/api/login", new { name = "Bob", password = Secret })).StatusCode);
    }

    [Fact]
    public async Task A_new_password_ends_other_sessions_and_names_ignore_case()
    {
        var server = Start();
        var admin = await Admin(server);
        var (here, _) = await Person(server, admin, "Eva", "music");
        var there = server.Visitor();
        (await there.PostAsJsonAsync("/api/login", new { name = "EVA", password = Secret })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, await Put(here, "password", new { current = "wrong", next = "another secret" }));
        Assert.Equal(HttpStatusCode.OK, await Put(here, "password", new { current = Secret, next = "another secret" }));
        Assert.Equal(HttpStatusCode.OK, await Put(here, "radio/paused", new { paused = true }));
        Assert.Equal(HttpStatusCode.Unauthorized, await Put(there, "radio/paused", new { paused = true }));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/users", new { name = "eva", password = Secret })).StatusCode);
    }

    [Fact]
    public async Task The_last_user_manager_cannot_be_removed()
    {
        var server = Start();
        var admin = await Admin(server);
        Assert.Equal(HttpStatusCode.Conflict, await Put(admin, "users/1", new { permissions = new[] { "music" }, blocked = false }));
        Assert.Equal(HttpStatusCode.Conflict, await Put(admin, "users/1", new { permissions = new[] { "users" }, blocked = true }));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync("/api/users/1")).StatusCode);
        var (second, id) = await Person(server, admin, "Second", "users");
        Assert.Equal(HttpStatusCode.OK, (await second.DeleteAsync("/api/users/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await second.DeleteAsync($"/api/users/{id}")).StatusCode);
    }

    [Fact]
    public async Task Guessing_a_password_means_waiting()
    {
        var server = Start();
        await Admin(server);
        async Task<HttpStatusCode> Try(string password) => (await server.Visitor().PostAsJsonAsync("/api/login", new { name = "admin", password })).StatusCode;
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, await Try("guess " + i));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Try(Secret));
        server.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.OK, await Try(Secret));
    }

    [Fact]
    public async Task Other_websites_cannot_send_commands()
    {
        var server = Start();
        var admin = await Admin(server);
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/radio/paused") { Content = JsonContent.Create(new { paused = true }) };
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.SendAsync(request)).StatusCode);
        Assert.False(Radio(server).Radio.Paused);
    }

    [Fact]
    public async Task The_plan_is_strict_and_reaches_the_engine()
    {
        // Tuesday 10:00 in Amsterdam.
        var server = Start();
        var admin = await Admin(server);
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/station", new { id = "slam" }));
        await Eventually(() => Last(server) == "slam");

        var slots = new[] { new { id = "a", day = 1, start = 605, end = 660, stationId = "npo2" } };
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/slots", new { slots, version = 1 }));
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/plan", new { on = true }));
        await Eventually(() => Last(server) is null);
        Assert.Equal(HttpStatusCode.Conflict, await Put(admin, "radio/station", new { id = "slam" }));

        server.Clock.Advance(TimeSpan.FromMinutes(5));
        await Eventually(() => Last(server) == "npo2");
        server.Clock.Advance(TimeSpan.FromMinutes(55));
        await Eventually(() => Last(server) is null);

        static string? Last(Server s) => s.Orders.LastOrDefault() is { ValueKind: JsonValueKind.Object } o && o.GetProperty("source") is { ValueKind: JsonValueKind.Object } x ? x.GetProperty("id").GetString() : null;
    }

    [Fact]
    public async Task Bad_plans_are_refused_and_editors_do_not_overwrite_each_other()
    {
        var server = Start();
        var admin = await Admin(server);
        object Block(string id, int day, int start, int end, string station = "npo1") => new { id, day, start, end, stationId = station };
        object[][] bad =
        [
            [Block("a", 0, 60, 120), Block("b", 0, 119, 180)], [Block("a", 7, 0, 60)], [Block("a", 0, 60, 60)], [Block("a", 0, -1, 60)],
            [Block("a", 0, 0, 1441)], [Block("a", 0, 0, 60, "gone")], [Block("a", 0, 0, 60), Block("a", 1, 0, 60)],
        ];
        foreach (var slots in bad) Assert.Equal(HttpStatusCode.BadRequest, await Put(admin, "radio/slots", new { slots, version = 1 }));
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/slots", new { slots = new[] { Block("a", 0, 60, 120), Block("b", 0, 120, 1440) }, version = 1 }));
        Assert.Equal(HttpStatusCode.Conflict, await Put(admin, "radio/slots", new { slots = Array.Empty<object>(), version = 1 }));
        Assert.Equal(2, Radio(server).Radio.Slots.Length);

        var stations = Radio(server).Radio.Stations.Where(s => s.Id != "npo1").ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, await Put(admin, "radio/stations", new { stations = new[] { new Station("f", "File", "file:///etc/passwd", "#ffffff") }, version = 2 }));
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/stations", new { stations, version = 2 }));
        Assert.Empty(Radio(server).Radio.Slots);
    }

    [Theory]
    // Summer time starts on 28 March 2027: 01:59 is followed by 03:00.
    [InlineData("2027-03-28T00:59:59Z", 6, 119)]
    [InlineData("2027-03-28T01:00:00Z", 6, 180)]
    // Summer time ends on 31 October 2027: 02:00 to 02:59 happens twice.
    [InlineData("2027-10-31T00:30:00Z", 6, 150)]
    [InlineData("2027-10-31T01:30:00Z", 6, 150)]
    [InlineData("2027-10-31T02:00:00Z", 6, 180)]
    [InlineData("2026-12-20T23:00:00Z", 0, 0)]
    public void Plan_times_are_wall_clock_times(string utc, int day, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
        var state = RadioState.Fresh with { PlanOn = true, Slots = [new("x", day, minute, minute + 1, "sky")] };
        Assert.Equal("sky", state.WantedAt(DateTimeOffset.Parse(utc), zone));
        Assert.Null(state.WantedAt(DateTimeOffset.Parse(utc).AddMinutes(1), zone));
    }

    [Fact]
    public async Task Everything_survives_a_restart_and_the_log_says_who()
    {
        var first = Start();
        var admin = await Admin(first);
        await Put(admin, "radio/eq", new { gains = new float[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 } });
        for (var i = 0; i < 30; i++) await Put(admin, "radio/volume", new { volume = i / 100f });
        await Put(admin, "radio/station", new { id = "sky" });
        await Put(admin, "radio/presets/Canteen", new { gains = new float[10] });
        first.Dispose();

        var second = Start();
        var view = Radio(second);
        Assert.Equal("sky", view.StationId);
        Assert.Equal(0.29f, view.Radio.Volume);
        Assert.Equal(10, view.Radio.Eq[9]);
        Assert.Equal("Canteen", view.Radio.Presets.Single().Name);

        var again = second.Visitor();
        (await again.PostAsJsonAsync("/api/login", new { name = "Admin", password = Secret })).EnsureSuccessStatusCode();
        var log = (await again.GetFromJsonAsync<JsonElement[]>("/api/activity"))!.Select(a => $"{a.GetProperty("who")} {a.GetProperty("what")}").ToArray();
        Assert.Equal(["Admin saved the preset Canteen", "Admin chose Sky Radio", "Admin set the volume to 29", "Admin changed the equaliser", "Admin set up BingBong"], log);
    }
}
