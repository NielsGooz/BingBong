using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;

namespace BingBong.Api;

/// <summary>The last engine state, for pages that connect between two updates. Null while the engine is unreachable.</summary>
public sealed class Latest
{
    private volatile object? _engine;
    public JsonElement? Engine
    {
        get => (JsonElement?)_engine;
        set => _engine = value;
    }
    public string? Token => Engine is { } e && e.TryGetProperty("token", out var t) ? t.GetString() : null;
}

/// <summary>Listening only. Commands are HTTP requests, so every single one passes the permission check.</summary>
public sealed class RadioHub(Latest latest, Radio radio, NowPlaying playing, Announcer announcer) : Hub
{
    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync("radio", radio.View);
        await Clients.Caller.SendAsync("state", latest.Engine);
        await Clients.Caller.SendAsync("track", playing.Track);
        await Clients.Caller.SendAsync("announcements", announcer.Waiting);
    }
}

/// <summary>Passes new radio state on to every open page, in order.</summary>
public sealed class Broadcast(Radio radio, IHubContext<RadioHub> hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var view in radio.Views.Reader.ReadAllAsync(stop)) await hub.Clients.All.SendAsync("radio", view, stop);
    }
}

/// <summary>Sends orders to the engine: at once after a change, and whenever the engine turns out to have other orders.</summary>
public sealed class EngineOrders(IHttpClientFactory http, Radio radio, Latest latest, ILogger<EngineOrders> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var sent = "";
        while (!stop.IsCancellationRequested)
        {
            var orders = radio.Desired();
            if (orders.Token != sent || (latest.Token is { } has && has != orders.Token))
            {
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    limit.CancelAfter(3000);
                    using var answer = await http.CreateClient("engine").PutAsJsonAsync("/desired", orders, limit.Token);
                    if (!answer.IsSuccessStatusCode) log.LogError("The engine refused its orders: {Text}", await answer.Content.ReadAsStringAsync(limit.Token));
                    sent = orders.Token;
                }
                catch (Exception e) when (!stop.IsCancellationRequested)
                {
                    sent = "";
                    log.LogWarning("Orders not delivered: {Message}", e.Message);
                }
            }
            // Wakes up on a change, and every second to look at the plan again.
            using var nap = CancellationTokenSource.CreateLinkedTokenSource(stop);
            nap.CancelAfter(1000);
            try
            {
                await radio.Changed.Reader.ReadAsync(nap.Token);
            }
            catch (OperationCanceledException) { /* Nothing changed. */ }
        }
    }
}

/// <summary>Reads the engine's event stream and passes it on to every open page.</summary>
public sealed class EngineRelay(IHttpClientFactory http, IHubContext<RadioHub> hub, Latest latest, NowPlaying playing, ILogger<EngineRelay> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Relay(stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                log.LogWarning("Engine unreachable: {Message}", e.Message);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            latest.Engine = null;
            await hub.Clients.All.SendAsync("state", null, stop);
            await Task.Delay(1000, stop);
        }
    }

    private async Task Relay(CancellationToken stop)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
        quiet.CancelAfter(5000); // A frozen engine keeps its connection open, so silence counts as lost.
        await using var stream = await http.CreateClient("engine").GetStreamAsync("/events", quiet.Token);
        await foreach (var item in SseParser.Create(stream, (_, data) => JsonSerializer.Deserialize<JsonElement>(data)).EnumerateAsync(quiet.Token))
        {
            quiet.CancelAfter(5000);
            if (item.EventType == "state")
            {
                latest.Engine = item.Data;
                playing.Hear(item.Data.GetProperty("sourceId").GetString(), item.Data.GetProperty("title").GetString());
            }
            await hub.Clients.All.SendAsync(item.EventType, item.Data, stop);
        }
    }
}
