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
    public ConcurrentQueue<string> Asked { get; } = new();
    /// <summary>The sound effects that the engine was asked to play.</summary>
    public ConcurrentQueue<string> Rung { get; } = new();
    /// <summary>The messages that came in over the intercom.</summary>
    public ConcurrentQueue<(string Query, byte[] Sound)> Heard { get; } = new();
    public volatile bool Busy;
    public static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3, 4];

    protected override void ConfigureWebHost(IWebHostBuilder web)
    {
        web.UseSetting("DATA", data);
        web.UseSetting("LIBRARY", Path.Combine(data, "library"));
        web.UseSetting("LIBRARY_GB", "0.000002"); // 2000 bytes
        web.ConfigureTestServices(s =>
        {
            s.AddSingleton<TimeProvider>(Clock);
            s.AddHttpClient("engine").ConfigurePrimaryHttpMessageHandler(() => new Engine(this, Path.Combine(data, "library")));
            s.AddHttpClient("tts").ConfigurePrimaryHttpMessageHandler(() => new Mouth());
            s.AddHttpClient("covers").ConfigurePrimaryHttpMessageHandler(() => new Shop(Asked));
        });
    }

    public HttpClient Visitor() => CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });

    /// <summary>Knows three songs, in the form the real shop answers. One has a picture on a server that is not the shop's.</summary>
    private sealed class Shop(ConcurrentQueue<string> asked) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            var url = request.RequestUri!;
            asked.Enqueue(Uri.UnescapeDataString(url.PathAndQuery));
            if (url.Host != "itunes.apple.com") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) });
            static object Song(string artist, string title, string art) => new { artistName = artist, trackName = title, artworkUrl100 = art };
            object[] songs =
            [
                Song("sombr", "homewrecker", "https://is1-ssl.mzstatic.com/a/100x100bb.jpg"),
                Song("Topic & Becky G", "SORRY PAPI", "https://is1-ssl.mzstatic.com/b/100x100bb.jpg"),
                Song("Evil", "Elsewhere", "https://evil.example/100x100bb.jpg"),
            ];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { results = songs }), null, "text/javascript") });
        }
    }

    /// <summary>The sound of a text is the text itself. "..." has nothing to say and "broken" breaks.</summary>
    private sealed class Mouth : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            var text = (await request.Content!.ReadFromJsonAsync<JsonElement>(stop)).GetProperty("text").GetString()!;
            return text == "broken" ? throw new HttpRequestException("no voice")
                : text == "..." ? new(HttpStatusCode.UnprocessableEntity)
                : new(HttpStatusCode.OK) { Content = new StringContent(text) };
        }
    }

    /// <summary>A file that says "sound 12 -20" is 12 s long with a loudness of -20. Anything else has no sound.</summary>
    private sealed class Engine(Server server, string library) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            async Task<string> Id() => (await request.Content!.ReadFromJsonAsync<JsonElement>(stop)).GetProperty("id").GetString()!;
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/desired":
                    server.Orders.Enqueue(await request.Content!.ReadFromJsonAsync<JsonElement>(stop));
                    return new(HttpStatusCode.OK);
                case "/play":
                    if (server.Busy) return new(HttpStatusCode.Conflict);
                    server.Rung.Enqueue(await Id());
                    return new(HttpStatusCode.OK);
                case "/talk":
                    if (server.Busy) return new(HttpStatusCode.Conflict);
                    server.Heard.Enqueue((request.RequestUri.Query, await request.Content!.ReadAsByteArrayAsync(stop)));
                    return new(HttpStatusCode.OK);
                case "/inspect":
                    var says = (await File.ReadAllTextAsync(Path.Combine(library, await Id()), stop)).Split(' ');
                    return says[0] != "sound" ? new(HttpStatusCode.BadRequest)
                        : new(HttpStatusCode.OK) { Content = JsonContent.Create(new { seconds = double.Parse(says[1]), title = says.ElementAtOrDefault(3), artist = says.ElementAtOrDefault(4), loudness = double.Parse(says[2]) }) };
                default: return new(HttpStatusCode.ServiceUnavailable);
            }
        }
    }
}

public sealed partial class ApiTests : IDisposable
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
        string[] open = ["/api/health", "/api/session", "/api/setup", "/api/login", "/api/logout", "/api/covers/{id}", "/api/logos/{id}"];
        // Read from the running server, so a new command without a check fails this test.
        var commands = server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => !open.Contains("/" + e.RoutePattern.RawText!.Trim('/')))
            .Select(e => (Path: "/" + e.RoutePattern.RawText!.Trim('/').Replace("{id:int}", "1").Replace("{name}", "x").Replace("{id}", "npo1"), Method: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods[0]))
            .Select(e => (Path: (e.Method, e.Path) == ("POST", "/api/library") ? "/api/library?name=x&effect=true" : e.Path == "/api/talk" ? "/api/talk?rate=48000&shittiness=50" : e.Path, e.Method))
            .Where(e => e.Path.StartsWith("/api")).ToArray();
        Assert.True(commands.Length >= 15, $"only {commands.Length} commands found");
        foreach (var (path, method) in commands)
        {
            HttpRequestMessage Ask() => new(new(method!), path) { Content = method is "GET" or "DELETE" ? null : Body(path) };
            Assert.True((await server.Visitor().SendAsync(Ask())).StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} is open to everyone");
            if (path != "/api/password" && (method, path) != ("GET", "/api/library")) Assert.True((await nobody.SendAsync(Ask())).StatusCode == HttpStatusCode.Forbidden, $"{method} {path} needs no permission");
        }

        static JsonContent Body(string path) => path switch
        {
            "/api/radio/eq" or "/api/radio/presets/x" => JsonContent.Create(new { gains = new float[10] }),
            "/api/radio/slots" => JsonContent.Create(new { slots = Array.Empty<object>(), version = 1 }),
            "/api/radio/alarms" => JsonContent.Create(new { alarms = Array.Empty<object>(), version = 1 }),
            "/api/library/playlists/npo1" => JsonContent.Create(new { name = "x", color = "#ffffff", shuffle = true, tracks = Array.Empty<string>() }),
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
        var (volume, _) = await Person(server, admin, "Volume", "volume");
        var (sound, _) = await Person(server, admin, "Sound", "sound");
        var (plan, _) = await Person(server, admin, "Plan", "plan");
        var (library, _) = await Person(server, admin, "Library", "library");
        var (effects, _) = await Person(server, admin, "Effects", "effects");
        (string Path, object Body, HttpClient Who)[] cases =
        [
            ("radio/paused", new { paused = true }, music), ("radio/volume", new { volume = 0.4 }, volume), ("radio/station", new { id = "npo1" }, music),
            ("radio/eq", new { gains = new float[10] }, sound), ("radio/presets/Mine", new { gains = new float[10] }, sound),
            ("radio/plan", new { on = false }, plan), ("radio/slots", new { slots = Array.Empty<object>(), version = 1 }, plan),
            ("library/playlists/mine", new { name = "Mine", color = "#ffffff", shuffle = true, tracks = Array.Empty<string>() }, library),
        ];
        foreach (var (path, body, who) in cases)
            foreach (var c in new[] { music, volume, sound, plan, library, effects })
                Assert.Equal(c == who ? HttpStatusCode.OK : HttpStatusCode.Forbidden, await Put(c, path, body));
        foreach (var c in new[] { music, volume, sound, plan, library, effects })
            Assert.Equal(c == effects ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await c.PostAsync("/api/effects/gong", null)).StatusCode);
    }

    [Fact]
    public async Task Taking_a_permission_away_or_blocking_works_on_open_sessions()
    {
        var server = Start();
        var admin = await Admin(server);
        var (bob, id) = await Person(server, admin, "Bob", "volume");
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

    // Every line was really sent by a station on 2026-12-15.
    [Theory]
    [InlineData("SLAM!", "Tate McRae - Housewife", "Housewife", "Tate McRae", true)]
    [InlineData("Radio 10", "Bryan Adams - I'm Ready (MTV Unplugged Version)", "I'm Ready (MTV Unplugged Version)", "Bryan Adams", true)]
    [InlineData("NPO Radio 2", "NPO Radio 2 - Met Morad - PowNed", "Met Morad", "PowNed", false)]
    [InlineData("NPO Radio 1", "NPO Radio 1 - Langs de Lijn En Omstreken - EO,NOS", "Langs de Lijn En Omstreken", "EO, NOS", false)]
    [InlineData("Qmusic", "Qmusic nieuws", "Qmusic nieuws", null, false)]
    public void Track_text_of_real_stations_is_understood(string station, string sent, string title, string? artist, bool song) =>
        Assert.Equal(new TrackText.Parts(title, artist, song), TrackText.Read(sent, station));

    [Fact]
    public void Text_without_a_track_shows_nothing()
    {
        Assert.Null(TrackText.Read("", "Qmusic"));
        Assert.Null(TrackText.Read(" - ", "Qmusic"));
    }

    [Fact]
    public async Task A_song_gets_its_cover_and_the_right_way_around()
    {
        var server = Start();
        var page = server.Visitor();
        var playing = server.Services.GetRequiredService<NowPlaying>();

        // Qmusic sends the title first. The shop knows better.
        playing.Hear("qmusic", "Homewrecker - SOMBR");
        await Eventually(() => playing.Track?.Cover is not null);
        Assert.Equal(("Homewrecker", "sombr"), (playing.Track!.Title, playing.Track.Artist));
        var picture = await page.GetAsync(playing.Track.Cover);
        Assert.Equal("image/png", picture.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Server.Png, await picture.Content.ReadAsByteArrayAsync());
        Assert.Contains(server.Asked, a => a.Contains("600x600bb"));

        // From then on also for songs the shop does not know.
        playing.Hear("qmusic", "Onbekend Lied - ONBEKENDE BAND");
        await Eventually(() => playing.Track?.Title == "Onbekend Lied");
        Assert.Equal("ONBEKENDE BAND", playing.Track!.Artist);
        Assert.Null(playing.Track.Cover);

        // Programmes are not songs, so nothing goes out for them.
        playing.Hear("npo2", "NPO Radio 2 - Met Morad - PowNed");
        await Eventually(() => playing.Track?.Title == "Met Morad");
        Assert.DoesNotContain(server.Asked, a => a.Contains("Morad"));

        // The same song again comes from memory.
        playing.Hear("538", "TOPIC & BECKY G - SORRY PAPI");
        await Eventually(() => playing.Track?.Cover is not null);
        Assert.Equal("Topic & Becky G", playing.Track!.Artist);
        var asked = server.Asked.Count;
        playing.Hear(null, null);
        await Eventually(() => playing.Track is null);
        playing.Hear("538", "TOPIC & BECKY G - SORRY PAPI");
        await Eventually(() => playing.Track?.Cover is not null);
        Assert.Equal(asked, server.Asked.Count);

        // A picture address outside the shop is never opened.
        playing.Hear("slam", "Evil - Elsewhere");
        await Eventually(() => playing.Track?.Artist == "Evil");
        await Eventually(() => server.Asked.Any(a => a.Contains("Evil")));
        await Task.Delay(200);
        Assert.Null(playing.Track!.Cover);
        Assert.Equal(HttpStatusCode.NotFound, (await page.GetAsync("/api/covers/nothing")).StatusCode);
    }

    [Fact]
    public async Task A_station_logo_is_stored_shown_to_everyone_and_removed_with_the_station()
    {
        var server = Start();
        var admin = await Admin(server);
        Task<HttpResponseMessage> Send(byte[] b) => admin.PutAsync("/api/radio/stations/npo1/logo", new ByteArrayContent(b));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("<svg onload='x'/>"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Send(new byte[500_001])).StatusCode);
        Assert.Null(Radio(server).Radio.Stations[0].Logo);
        Assert.Equal(HttpStatusCode.OK, (await Send(Server.Png)).StatusCode);
        Assert.Equal(Server.Png, await server.Visitor().GetByteArrayAsync("/api/logos/npo1"));

        // A page that saves the list of stations can neither remove a logo nor make one up.
        var radio = Radio(server).Radio;
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/stations", new { stations = radio.Stations.Select(s => s with { Logo = "made up" }), version = radio.PlanVersion }));
        Assert.Equal(radio.Stations.Select(s => s.Logo), Radio(server).Radio.Stations.Select(s => s.Logo));

        radio = Radio(server).Radio;
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/stations", new { stations = radio.Stations[1..], version = radio.PlanVersion }));
        Assert.Equal(HttpStatusCode.NotFound, (await server.Visitor().GetAsync("/api/logos/npo1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(Server.Png)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync("/api/radio/stations/npo2/logo", new ByteArrayContent(Server.Png))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/radio/stations/npo2/logo")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.Visitor().GetAsync("/api/logos/npo2")).StatusCode);
    }

    [Fact]
    public async Task A_slow_disk_does_not_hold_up_the_sound_and_a_failed_save_is_undone()
    {
        var server = Start();
        var admin = await Admin(server);
        float? Bass() => server.Orders.LastOrDefault() is { ValueKind: JsonValueKind.Object } o ? o.GetProperty("eq")[0].GetSingle() : null;
        await Eventually(() => Bass() == 0);

        using var other = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_data, "bingbong.db")}");
        other.Open();
        void Sql(string text)
        {
            using var command = other.CreateCommand();
            command.CommandText = text;
            command.ExecuteNonQuery();
        }
        Sql("BEGIN IMMEDIATE"); // Nobody else can save now.
        var change = Put(admin, "radio/eq", new { gains = new float[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0 } });
        await Eventually(() => Bass() == 6);
        Assert.False(change.IsCompleted); // The answer still means "saved".
        Sql("COMMIT");
        Assert.Equal(HttpStatusCode.OK, await change);

        Sql("CREATE TRIGGER broken BEFORE UPDATE ON Settings BEGIN SELECT RAISE(ABORT, 'disk full'); END");
        Assert.Equal(HttpStatusCode.InternalServerError, await Put(admin, "radio/eq", new { gains = new float[] { 9, 0, 0, 0, 0, 0, 0, 0, 0, 0 } }));
        Assert.Equal(6, Radio(server).Radio.Eq[0]);
        await Eventually(() => Bass() == 6);
    }
}
