using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using BingBong.Api;
using Microsoft.Extensions.DependencyInjection;

/// <summary>The intercom: who may talk, when, and for how long.</summary>
public sealed partial class ApiTests
{
    /// <summary>Opens the channel as a page does, with the session cookie and the Origin header of a browser.</summary>
    private static async Task<WebSocket> Open(Server server, string? name, string origin = "https://localhost", string query = "rate=48000&shittiness=50")
    {
        var cookie = "";
        if (name is not null)
        {
            var answer = (await server.Visitor().PostAsJsonAsync("/api/login", new { name, password = Secret })).EnsureSuccessStatusCode();
            cookie = answer.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        }
        var client = server.Server.CreateWebSocketClient();
        client.ConfigureRequest = r =>
        {
            r.Headers.Cookie = cookie;
            r.Headers.Origin = origin;
        };
        return await client.ConnectAsync(new Uri($"wss://localhost/api/talk?{query}"), default);
    }

    private static Task Send(WebSocket socket, byte[] sound) => socket.SendAsync(sound, WebSocketMessageType.Binary, true, default);

    /// <summary>Lets go of the button, and returns what the page is told.</summary>
    private static async Task<string?> Release(WebSocket socket)
    {
        await socket.SendAsync("end"u8.ToArray(), WebSocketMessageType.Text, true, default);
        return await Closed(socket);
    }

    private static async Task<string?> Closed(WebSocket socket)
    {
        using var limit = new CancellationTokenSource(10_000);
        while ((await socket.ReceiveAsync(new byte[100], limit.Token)).MessageType != WebSocketMessageType.Close) { }
        return socket.CloseStatus == WebSocketCloseStatus.NormalClosure ? null : socket.CloseStatusDescription;
    }

    [Fact]
    public async Task Only_people_with_the_permission_talk_and_only_from_our_own_page()
    {
        var server = Start();
        var admin = await Admin(server);
        await Person(server, admin, "Bob", "intercom");
        await Person(server, admin, "Eve", "music", "volume", "sound", "plan", "library", "effects", "announce", "users");
        foreach (var (name, origin, query, status) in new[]
        {
            (null, "https://localhost", "rate=48000&shittiness=50", "401"), ("Eve", "https://localhost", "rate=48000&shittiness=50", "403"),
            ("Bob", "https://evil.example", "rate=48000&shittiness=50", "403"), ("Bob", "null", "rate=48000&shittiness=50", "403"),
            ("Bob", "https://localhost", "rate=1&shittiness=50", "400"), ("Bob", "https://localhost", "rate=48000&shittiness=101", "400"),
        })
            Assert.Contains(status, (await Assert.ThrowsAnyAsync<Exception>(() => Open(server, name, origin, query))).Message);

        using var socket = await Open(server, "Bob");
        await Send(socket, [1, 2, 3, 4]);
        await Send(socket, [5, 6]);
        Assert.Null(await Release(socket));
        var (asked, sound) = Assert.Single(server.Heard);
        Assert.Equal("?name=Bob%20is%20talking&rate=48000&shittiness=50", asked);
        Assert.Equal([1, 2, 3, 4, 5, 6], sound);
        var log = await admin.GetFromJsonAsync<JsonElement>("/api/activity");
        Assert.Contains(log.EnumerateArray(), a => a.GetProperty("who").GetString() == "Bob" && a.GetProperty("what").GetString()!.StartsWith("talked over the intercom"));
    }

    [Fact]
    public async Task Announcements_play_in_order_wait_for_the_engine_and_can_be_taken_back()
    {
        var server = Start();
        var admin = await Admin(server);
        var (bob, _) = await Person(server, admin, "Bob", "announce");
        var (eve, _) = await Person(server, admin, "Eve", "intercom");
        Task<HttpResponseMessage> Say(HttpClient c, string text, string voice = "noor", int shittiness = 30) => c.PostAsJsonAsync("/api/announcements", new { text, voice, shittiness });
        Assert.Equal(HttpStatusCode.Forbidden, (await Say(eve, "no")).StatusCode);
        foreach (var answer in new[] { await Say(bob, " "), await Say(bob, new string('x', 301)), await Say(bob, "x", "../x"), await Say(bob, "x", "noor", 101), await Say(bob, "...") })
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Say(bob, "broken")).StatusCode);

        // Someone talks, so they wait. What went wrong before does not count for the limit.
        server.Busy = true;
        foreach (var text in new[] { "one", "two", "three" }) Assert.Equal(HttpStatusCode.OK, (await Say(bob, text)).StatusCode);
        var fourth = await Say(bob, "four");
        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.Contains("again in 60 seconds", await fourth.Content.ReadAsStringAsync());
        var announcer = server.Services.GetRequiredService<Announcer>();
        Assert.Equal(["one", "two", "three"], announcer.Waiting.Select(a => a.Text));
        // Also the first one, that is being tried right now.
        Assert.Equal(HttpStatusCode.OK, (await bob.DeleteAsync($"/api/announcements/{announcer.Waiting[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/announcements/{announcer.Waiting[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync("/api/announcements/x")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Say(admin, "five", "michael", 100)).StatusCode);
        server.Busy = false;
        await Eventually(() => announcer.Waiting.Length == 0);
        Assert.Equal([("?name=Announcement%20by%20Bob&rate=24000&shittiness=30", "three"), ("?name=Announcement%20by%20Admin&rate=24000&shittiness=100", "five")],
            server.Heard.Select(h => (h.Query, System.Text.Encoding.UTF8.GetString(h.Sound))));
    }

    [Fact]
    public async Task One_talker_at_a_time_then_a_waiting_time_and_never_longer_than_a_minute()
    {
        var server = Start();
        var admin = await Admin(server);
        await Person(server, admin, "Bob", "intercom");
        using var first = await Open(server, "Bob");
        await Send(first, new byte[100]);
        using (var second = await Open(server, "Admin")) Assert.Equal("Bob is talking. Wait until the message is done.", await Closed(second));
        Assert.Null(await Release(first));

        using (var again = await Open(server, "Bob")) Assert.Equal("You can talk again in 5 seconds.", await Closed(again));
        server.Clock.Advance(TimeSpan.FromSeconds(5));
        using (var again = await Open(server, "Bob"))
        {
            await Send(again, new byte[100]);
            await Eventually(() => server.Heard.Count == 1);
            await Task.Delay(200);
            server.Clock.Advance(TimeSpan.FromSeconds(61));
            await Send(again, new byte[100]);
            Assert.Equal("A message can be one minute at most.", await Closed(again));
        }

        // A phone that is suddenly gone does not keep the channel.
        using (var lost = await Open(server, "Admin"))
        {
            await Send(lost, new byte[100]);
            lost.Abort();
        }
        await Eventually(() => server.Heard.Count == 3);
        server.Clock.Advance(TimeSpan.FromSeconds(6));
        server.Busy = true;
        using (var busy = await Open(server, "Bob"))
        {
            await Send(busy, new byte[100]);
            Assert.Contains("The intercom is busy", await Release(busy));
        }
    }
}
