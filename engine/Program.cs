using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BingBong.Engine;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddJsonConsole();
// Event streams never end by themselves, so a restart must not wait for them.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));

var source = builder.Configuration["SOURCE"] is { Length: > 0 } s ? s : throw new InvalidOperationException("Set SOURCE to a file or a stream URL.");
var target = builder.Configuration["TARGET"] ?? "rtsp://mediamtx:8554/live/everywhere";
var stateFile = Path.Combine(builder.Configuration["DATA"] ?? "/data", "engine.json");

var input = new Ring(Audio.Rate * Audio.Channels * 4);
var output = new Ring(Audio.Frame * 16);
// A stream needs 1 s in hand against network hiccups. A file does not.
var mixer = new Mixer(input, Decoder.IsLive(source), Decoder.IsLive(source) ? Audio.Rate * Audio.Channels : Audio.Frame * 4)
{
    Paused = Saved.Load(stateFile).Paused,
};

builder.Services
    .AddSingleton(mixer)
    .AddSingleton(sp => new AudioLoop(mixer, output))
    .AddSingleton(sp => new Decoder(source, input, sp.GetRequiredService<ILogger<Decoder>>()))
    .AddSingleton(sp => new Encoder(target, output, sp.GetRequiredService<ILogger<Encoder>>()))
    .AddHostedService(sp => sp.GetRequiredService<AudioLoop>())
    .AddHostedService(sp => sp.GetRequiredService<Decoder>())
    .AddHostedService(sp => sp.GetRequiredService<Encoder>());

var app = builder.Build();
var loop = app.Services.GetRequiredService<AudioLoop>();
var decoder = app.Services.GetRequiredService<Decoder>();
var encoder = app.Services.GetRequiredService<Encoder>();

EngineState State() => new(
    mixer.Paused, mixer.Sounding, decoder.Running, encoder.Running, loop.Frames, loop.Skipped, loop.Dropped,
    mixer.Underruns, decoder.Restarts, encoder.Restarts, loop.Allocated, Math.Round(loop.SlowestMs, 2));

// Internal only. nginx does not expose the engine, the API is its only client.
app.MapGet("/healthz", () => loop.Alive && encoder.Running ? Results.Ok(State()) : Results.Json(State(), statusCode: 503));
app.MapPut("/paused", (PausedRequest body) =>
{
    mixer.Paused = body.Paused;
    Saved.Store(stateFile, new Saved(body.Paused));
    return Results.Ok(State());
});
app.MapGet("/events", (CancellationToken stop) => TypedResults.ServerSentEvents(Events(stop)));
app.Run();

async IAsyncEnumerable<SseItem<JsonElement>> Events([EnumeratorCancellation] CancellationToken stop)
{
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(45));
    bool? paused = null;
    for (var n = 0; await timer.WaitForNextTickAsync(stop); n++)
    {
        if (n % 22 == 0 || paused != mixer.Paused)
        {
            paused = mixer.Paused;
            yield return new(JsonSerializer.SerializeToElement(State(), JsonSerializerOptions.Web), "state");
        }
        var (left, right, peak) = mixer.Levels;
        yield return new(JsonSerializer.SerializeToElement(new[] { left, right, peak }), "meters");
    }
}

public record PausedRequest(bool Paused);
public record EngineState(
    bool Paused, bool Sounding, bool Decoder, bool Encoder, long Frames, long Skipped, long Dropped,
    long Underruns, int DecoderRestarts, int EncoderRestarts, long AudioThreadAllocated, double SlowestFrameMs);

/// <summary>What the engine remembers itself, so it plays on without the API.</summary>
public record Saved(bool Paused = false)
{
    public static Saved Load(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public static void Store(string file, Saved value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(value));
        File.Move(file + ".tmp", file, overwrite: true);
    }
}
