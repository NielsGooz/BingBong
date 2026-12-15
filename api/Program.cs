using System.Net.ServerSentEvents;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddJsonConsole();
// Event streams never end by themselves, so a restart must not wait for them.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
builder.Services.AddSignalR();
builder.Services.AddSingleton<Latest>();
builder.Services.AddHttpClient("engine", c =>
{
    c.BaseAddress = new Uri(builder.Configuration["ENGINE"] ?? "http://engine:8080");
    c.Timeout = Timeout.InfiniteTimeSpan; // The event stream never ends.
});
builder.Services.AddHostedService<EngineRelay>();

var app = builder.Build();
app.MapGet("/api/health", (Latest latest) => latest.Engine is { } e ? Results.Ok(e) : Results.Json(new { engine = "unreachable" }, statusCode: 503));
app.MapHub<RadioHub>("/hub");
app.Run();

/// <summary>The last engine state, for pages that connect between two updates. Null while the engine is unreachable.</summary>
public sealed class Latest
{
    private volatile object? _engine;
    public JsonElement? Engine
    {
        get => (JsonElement?)_engine;
        set => _engine = value;
    }
}

/// <summary>Listening only. Commands arrive in phase 2, together with users and permissions.</summary>
public sealed class RadioHub(Latest latest) : Hub
{
    public override Task OnConnectedAsync() => Clients.Caller.SendAsync("state", latest.Engine);
}

/// <summary>Reads the engine's event stream and passes it on to every open page.</summary>
public sealed class EngineRelay(IHttpClientFactory http, IHubContext<RadioHub> hub, Latest latest, ILogger<EngineRelay> log) : BackgroundService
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
            if (item.EventType == "state") latest.Engine = item.Data;
            await hub.Clients.All.SendAsync(item.EventType, item.Data, stop);
        }
    }
}
