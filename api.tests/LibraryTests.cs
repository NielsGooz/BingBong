using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BingBong.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Own music, sound effects and alarms.</summary>
public sealed partial class ApiTests
{
    private static Task<HttpResponseMessage> Upload(HttpClient c, string name, string content, bool effect = false) =>
        c.PostAsync($"/api/library?name={Uri.EscapeDataString(name)}&effect={effect}", new ByteArrayContent(Encoding.ASCII.GetBytes(content)));
    private static Library Files(Server s) => s.Services.GetRequiredService<Library>();
    private string[] Stored => [.. Directory.EnumerateFiles(Path.Combine(_data, "library")).Select(f => Path.GetFileName(f))];
    private static JsonElement? Source(Server s) => s.Orders.LastOrDefault() is { ValueKind: JsonValueKind.Object } o && o.GetProperty("source") is { ValueKind: JsonValueKind.Object } x ? x : null;
    private static string Items(Server s) => Source(s) is { } x && x.GetProperty("items") is { ValueKind: JsonValueKind.Array } i ? string.Join(",", i.EnumerateArray().Select(t => t.GetProperty("id").GetString())) : "";

    [Fact]
    public async Task Only_files_with_sound_get_into_the_library()
    {
        var server = Start();
        var admin = await Admin(server);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(admin, "holiday.jpg", "picture")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(admin, "x.mp3", "")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(admin, "long.mp3", "sound 31 -9", effect: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Upload(admin, "big.mp3", new string('x', 2001))).StatusCode);
        Assert.Empty(Stored);

        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, "../../Wham! - Last_Christmas.mp3", "sound 262 -20")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, "track01.mp3", "sound 100 -40 Intro Someone")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, "air horn.wav", "sound 2 -9 Tag", effect: true)).StatusCode);
        var own = Files(server).View.Sounds.Where(s => !s.BuiltIn).ToArray();
        Assert.Equal([("Last Christmas", "Wham!"), ("Intro", "Someone"), ("air horn", null)], own.Select(s => (s.Title, s.Artist)));
        Assert.Equal([8, 12, -3], own.Select(s => Files(server).Song(s.Id)!.Gain)); // To -12 LUFS, by 12 dB at most.
        Assert.Equal(own.Select(s => s.Id).Order(), Stored.Order());

        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/library/{own[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/library/{own[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/library/gong")).StatusCode);
        Assert.Equal(2, Stored.Length);
    }

    [Fact]
    public async Task A_playlist_works_like_a_station()
    {
        var server = Start();
        var admin = await Admin(server);
        await Upload(admin, "A - One.mp3", "sound 100 -12");
        await Upload(admin, "B - Two.mp3", "sound 100 -12");
        await Upload(admin, "horn.mp3", "sound 2 -12", effect: true);
        var ids = Files(server).View.Sounds.Where(s => !s.BuiltIn).Select(s => s.Id).ToArray();
        Task<HttpStatusCode> Save(params string[] tracks) => Put(admin, "library/playlists/party", new { name = "Christmas party", color = "#ff0000", shuffle = false, tracks });
        Assert.Equal(HttpStatusCode.BadRequest, await Put(admin, "library/playlists/party", new { name = "", color = "#ff0000", shuffle = false, tracks = ids[..1] }));
        Assert.Equal(HttpStatusCode.Conflict, await Put(admin, "library/playlists/npo1", new { name = "x", color = "#ff0000", shuffle = false, tracks = ids[..1] }));
        Assert.Equal(HttpStatusCode.Conflict, await Save(ids)); // An effect is not a song.
        Assert.Equal(HttpStatusCode.OK, await Save(ids[..2]));

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/radio/skip", null)).StatusCode); // Nothing plays.
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/station", new { id = "party" }));
        await Eventually(() => Items(server) == $"{ids[0]},{ids[1]}");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/radio/skip", null)).StatusCode);
        await Eventually(() => Source(server)?.GetProperty("turn").GetInt32() == 1);
        // A change reaches the engine while the playlist plays.
        Assert.Equal(HttpStatusCode.OK, await Save(ids[1], ids[0]));
        await Eventually(() => Items(server) == $"{ids[1]},{ids[0]}");
        await admin.DeleteAsync($"/api/library/{ids[0]}");
        await Eventually(() => Items(server) == ids[1]);

        // The week plan can use it, and the list of stations cannot change or remove it.
        var radio = Radio(server).Radio;
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/slots", new { slots = new[] { new Slot("a", 1, 600, 660, "party") }, version = radio.PlanVersion }));
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/stations", new { stations = new[] { radio.Stations[0], new("evil", "Evil", Station.Playlist, "#ffffff") }, version = radio.PlanVersion + 1 }));
        Assert.Equal(["npo1", "party"], Radio(server).Radio.Stations.Select(s => s.Id));
        Assert.Single(Radio(server).Radio.Slots);

        // Survives a restart.
        Assert.Equal([ids[1]], Files(Start()).View.Playlists.Single().Tracks);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/library/playlists/party")).StatusCode);
        Assert.Empty(Radio(server).Radio.Slots);
        Assert.Empty(Files(server).View.Playlists);
        await Eventually(() => server.Orders.Last().GetProperty("source").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task One_person_cannot_keep_the_speaker_busy()
    {
        var server = Start();
        var admin = await Admin(server);
        var (bob, _) = await Person(server, admin, "Bob", "effects");
        Task<HttpStatusCode> Play(HttpClient c, string id) => c.PostAsync($"/api/effects/{id}", null).ContinueWith(t => t.Result.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await Play(bob, "nothing"));
        server.Busy = true;
        Assert.Equal(HttpStatusCode.Conflict, await Play(bob, "gong"));
        server.Busy = false;
        var quick = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Play(bob, "gong")));
        Assert.Single(quick, HttpStatusCode.OK);
        Assert.Equal(9, quick.Count(c => c == HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.OK, await Play(admin, "alarm"));
        server.Clock.Advance(TimeSpan.FromSeconds(16)); // The gong takes 7 s, and then 10 s.
        Assert.Equal(HttpStatusCode.TooManyRequests, await Play(bob, "gong"));
        server.Clock.Advance(TimeSpan.FromSeconds(1.1));
        Assert.Equal(HttpStatusCode.OK, await Play(bob, "gong"));
        Assert.Equal(["gong", "alarm", "gong"], server.Rung);
    }

    [Fact]
    public async Task Alarms_ring_once_on_their_minute_also_around_a_restart()
    {
        // Tuesday 10:00 in Amsterdam is 09:00 UTC. The plan is off and the music is paused: alarms ring anyway.
        var start = new DateTimeOffset(2026, 12, 15, 8, 58, 30, TimeSpan.Zero);
        var server = Start(start);
        var admin = await Admin(server);
        await Put(admin, "radio/paused", new { paused = true });
        Alarm Ring(string id, int minute, string effect = "gong", bool on = true, params int[] days) => new(id, days.Length == 0 ? [0, 1, 2, 3, 4] : days, minute, effect, on);
        Task<HttpStatusCode> Save(params Alarm[] alarms) => Put(admin, "radio/alarms", new { alarms, version = Radio(server).Radio.PlanVersion });
        Alarm[][] bad = [[Ring("a", 1440)], [Ring("a", -1)], [Ring("a", 1, "nothing")], [Ring("a", 1, days: 7)], [Ring("a", 1), Ring("a", 2)], [new("a", [], 1, "gong", true)]];
        foreach (var alarms in bad) Assert.Equal(HttpStatusCode.BadRequest, await Save(alarms));
        Assert.Equal(HttpStatusCode.OK, await Save(
            Ring("a", 600), Ring("off", 600, "alarm", on: false), Ring("other day", 600, "alarm", days: 2), Ring("b", 601, "break-bell"), Ring("c", 601, "break-over")));
        await Task.Delay(600);
        Assert.Empty(server.Rung);

        server.Clock.Advance(TimeSpan.FromSeconds(90)); // 10:00:00
        await Eventually(() => server.Rung.Count == 1);
        server.Clock.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(600);
        Assert.Equal(["gong"], server.Rung);

        // A restart does not ring again, also when the clock was put back a little.
        server.Dispose();
        _servers.Remove(server);
        server = Start(start.AddSeconds(80));
        _ = server.Services;
        await Task.Delay(600);
        server.Clock.Advance(TimeSpan.FromSeconds(40));
        await Task.Delay(600);
        Assert.Empty(server.Rung);

        // Two at the same time ring one after the other, and wait while the speaker is busy.
        server.Busy = true;
        server.Clock.Advance(TimeSpan.FromSeconds(30)); // 10:01:00
        await Task.Delay(600);
        server.Busy = false;
        await Eventually(() => server.Rung.Count == 2);
        Assert.Equal(["break-bell", "break-over"], server.Rung);

        // Nothing at 10:02, and the next day only the alarm of that day comes with it. Minutes in between that were slept through stay quiet.
        server.Clock.Advance(TimeSpan.FromMinutes(1));
        await Task.Delay(600);
        server.Clock.Advance(TimeSpan.FromDays(1) - TimeSpan.FromMinutes(2)); // Wednesday 10:00
        await Eventually(() => server.Rung.Count == 4);
        Assert.Equal(["gong", "alarm"], server.Rung.Skip(2));
    }

    [Fact]
    public async Task A_sound_that_an_alarm_uses_cannot_be_deleted()
    {
        var server = Start();
        var admin = await Admin(server);
        await Upload(admin, "horn.mp3", "sound 2 -12", effect: true);
        var id = Files(server).View.Sounds[^1].Id;
        var version = Radio(server).Radio.PlanVersion;
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/alarms", new { alarms = new[] { new Alarm("a", [0], 1, id, false) }, version }));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/library/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await Put(admin, "radio/alarms", new { alarms = Array.Empty<Alarm>(), version = version + 1 }));
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/library/{id}")).StatusCode);
    }

    [Fact]
    public async Task An_older_database_keeps_everything_and_its_admin_gets_the_new_permissions()
    {
        var options = new DbContextOptionsBuilder<Db>().UseSqlite($"Data Source={Path.Combine(_data, "bingbong.db")};Pooling=False").Options;
        await using (var old = new Db(options))
        {
            await old.GetService<IMigrator>().MigrateAsync("Logos");
            const string radio = """{"Paused":false,"Volume":0.4,"Eq":[1,0,0,0,0,0,0,0,0,0],"Presets":[],"Stations":[{"Id":"x","Name":"Mine","Url":"https://x/","Color":"#ffffff","Logo":null}],"Slots":[],"PlanOn":false,"Picked":"x","PlanVersion":7}""";
            await old.Database.ExecuteSqlAsync($"INSERT INTO Settings (Id, Value) VALUES ('radio', {radio})");
            foreach (var (name, may) in new[] { ("Boss", 15), ("DJ", 1), ("Tech", 2) })
                await old.Database.ExecuteSqlAsync($"INSERT INTO Users (Name, PasswordHash, Permissions, Blocked, Stamp) VALUES ({name}, '', {may}, 0, 's')");
        }
        var server = Start();
        Assert.Equal(("x", 0.4f, 7), (Radio(server).StationId, Radio(server).Radio.Volume, Radio(server).Radio.PlanVersion));
        Assert.Empty(Radio(server).Radio.Alarms);
        // Music used to include the volume, so nobody loses it.
        Assert.Equal([Permission.All, Permission.Music | Permission.Volume, Permission.Sound], server.Services.GetRequiredService<Accounts>().All().Select(u => UserView.Parse(u.Permissions)));
        await Eventually(() => Source(server)?.GetProperty("id").GetString() == "x");
    }
}
