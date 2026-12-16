using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BingBong.Engine;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddJsonConsole();
// Event streams never end by themselves, so a restart must not wait for them.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));

var target = builder.Configuration["TARGET"] ?? "rtsp://mediamtx:8554/live/everywhere";
var stateFile = Path.Combine(builder.Configuration["DATA"] ?? "/data", "engine.json");
var output = new Ring(Audio.Frame * 16);
var library = new Library(builder.Configuration["LIBRARY"] ?? "/library");

builder.Services
    .AddSingleton(library)
    .AddSingleton<Mixer>()
    .AddSingleton<Player>()
    .AddSingleton(sp => new AudioLoop(sp.GetRequiredService<Mixer>(), output))
    .AddSingleton(sp => new Encoder(target, output, sp.GetRequiredService<ILogger<Encoder>>()))
    .AddHostedService(sp => sp.GetRequiredService<AudioLoop>())
    .AddHostedService(sp => sp.GetRequiredService<Player>())
    .AddHostedService(sp => sp.GetRequiredService<Encoder>());

var app = builder.Build();
var mixer = app.Services.GetRequiredService<Mixer>();
var player = app.Services.GetRequiredService<Player>();
var loop = app.Services.GetRequiredService<AudioLoop>();
var encoder = app.Services.GetRequiredService<Encoder>();
var gate = new Lock();
var token = "";
// The engine remembers its last orders, so it plays on after a restart without the API.
if (Desired.Load(stateFile) is { } saved) Apply(saved);
// Calculating a bell takes a moment, so that happens before anyone presses the button.
_ = Task.Run(() => Chimes.Names.Select(Chimes.Find).ToArray());

// Internal only. nginx does not expose the engine, the API is its only client.
app.MapGet("/healthz", () => loop.Alive && encoder.Running ? Results.Ok(State()) : Results.Json(State(), statusCode: 503));
app.MapPut("/desired", (Desired body) =>
{
    if (body.Problem() is { } problem) return Results.BadRequest(problem);
    lock (gate)
    {
        Apply(body);
        body.Store(stateFile);
    }
    return Results.Ok(State());
});
app.MapPost("/probe", async (ProbeRequest body, CancellationToken stop) =>
    Decoder.IsLive(body.Url) ? Results.Ok(new { result = await Probe.Listen(body.Url, stop) }) : Results.BadRequest());
// An uploaded file: is there sound in it, how long is it, and how loud?
app.MapPost("/inspect", async (FileRequest body, CancellationToken stop) =>
    Library.IsId(body.Id) && await library.Inspect(body.Id, stop) is { } about ? Results.Ok(about) : Results.BadRequest());
app.MapPost("/play", async (FileRequest body, CancellationToken stop) =>
{
    if (!Library.IsId(body.Id) || (Chimes.Find(body.Id) ?? await library.Effect(body.Id, stop)) is not { } samples) return Results.BadRequest();
    return mixer.Ring(new Shot(body.Id, samples)) ? Results.Ok() : Results.Conflict();
});
// The body is 16-bit mono sound, live from a microphone or a finished announcement. The answer comes when the last word was played.
app.MapPost("/talk", async (string name, int rate, int shittiness, HttpRequest request, CancellationToken stop) =>
{
    if (rate is < 8000 or > 192000 || shittiness is < 0 or > 100) return Results.BadRequest();
    var voice = new Voice(name, shittiness / 100f);
    if (!mixer.Open(voice)) return Results.Conflict();
    try
    {
        await voice.Listen(request.Body, rate, stop);
        voice.End();
        while (mixer.Voice == voice) await Task.Delay(20, stop);
    }
    catch (Exception e) when (e is IOException or OperationCanceledException)
    {
        voice.Cut(); // Taken back by the server. A talker who lost the connection ends in the normal way.
    }
    return Results.Ok();
});
app.MapPost("/hush", () => mixer.Shot?.Stop());
app.MapGet("/events", (CancellationToken stop) => TypedResults.ServerSentEvents(Events(stop)));
app.Run();

void Apply(Desired d)
{
    mixer.Mix = new Mix(d.Paused, d.Volume, d.Eq);
    player.Tune(d.Source);
    token = d.Token;
}

EngineState State() => new(
    token, mixer.Mix.Paused, player.Signal, player.Source?.Id, encoder.Running, loop.Frames, loop.Skipped, loop.Dropped,
    player.Underruns, encoder.Restarts, loop.Allocated, Math.Round(loop.SlowestMs, 2),
    player.Title, Math.Round(player.InHand, 2), Math.Round((player.Speed - 1) * 1e6), mixer.Shot?.Id, mixer.Voice?.Name);

async IAsyncEnumerable<SseItem<JsonElement>> Events([EnumeratorCancellation] CancellationToken stop)
{
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(45));
    var last = "";
    for (var n = 0; await timer.WaitForNextTickAsync(stop); n++)
    {
        var key = token + player.Signal + player.Title + mixer.Shot?.Id + mixer.Voice?.Name;
        if (n % 22 == 0 || key != last)
        {
            last = key;
            yield return new(JsonSerializer.SerializeToElement(State(), JsonSerializerOptions.Web), "state");
        }
        var (left, right, peak) = mixer.Levels;
        yield return new(JsonSerializer.SerializeToElement(new[] { left, right, peak }), "meters");
    }
}

public record ProbeRequest(string Url);
public record FileRequest(string Id);
public record EngineState(
    string Token, bool Paused, string Signal, string? SourceId, bool Encoder, long Frames, long Skipped, long Dropped,
    long Underruns, int EncoderRestarts, long AudioThreadAllocated, double SlowestFrameMs,
    // What the station says it plays or the id of the song, the seconds in its buffer, and how much faster than normal it plays, in millionths.
    string Title, double InHand, double SpeedPpm, string? Effect,
    // Who talks over the intercom.
    string? Talker);

/// <summary>The full set of orders from the API. Token names this set, so the API can see whether the engine has it.</summary>
public record Desired(string Token, bool Paused, float Volume, float[] Eq, Source? Source)
{
    public string? Problem() =>
        Volume is not (>= 0 and <= 1) ? "volume must be 0 to 1"
        : Eq is not { Length: Equaliser.Bands } || !Eq.All(g => Math.Abs(g) <= Equaliser.Max) ? "eq must be 10 gains of -12 to 12"
        : Source is { Url: { } url } && !Decoder.IsLive(url) ? "the source must be an http address"
        : Source is { Url: null } && (Source.Items is not { Length: > 0 and <= 2000 } || !Source.Items.All(i => Library.IsId(i?.Id) && Math.Abs(i!.Gain) <= 20)) ? "a playlist has 1 to 2000 songs"
        : null;

    public static Desired? Load(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<Desired>(File.ReadAllText(file)) is { } d && d.Problem() is null ? d : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Store(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this));
        File.Move(file + ".tmp", file, overwrite: true);
    }
}
