using System.Net;
using System.Net.WebSockets;

namespace BingBong.Api;

/// <summary>
/// The microphone of one person, live to the engine. One talker at a time, with a longest message and a waiting time.
/// The sound comes in over a WebSocket as 16-bit mono, and is never stored.
/// </summary>
public sealed class Talker(IHttpClientFactory http, ActivityLog log, TimeProvider clock, ILogger<Talker> logger)
{
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);
    /// <summary>After a message the same person waits this long, so nobody can keep the speaker busy.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);
    private readonly Dictionary<int, DateTimeOffset> _free = [];
    private string? _talking; // Both under the lock of _free.

    /// <summary>Ends when the last word was played. A page cannot read why a WebSocket was refused, so the reason comes when it closes.</summary>
    public async Task Talk(HttpContext context, User by, int rate, int shittiness)
    {
        if (!context.WebSockets.IsWebSocketRequest) throw new Refused("Talking needs a WebSocket.");
        // Browsers let any website open a WebSocket to any address.
        if (context.Request.Headers.Origin.ToString() is { Length: > 0 } origin
            && !(Uri.TryCreate(origin, UriKind.Absolute, out var from) && from.Authority == context.Request.Host.Value)) throw new Refused("Other websites cannot talk here.", 403);
        if (rate is < 8000 or > 192000 || shittiness is < 0 or > 100) throw new Refused("This sound cannot be played.");

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var problem = Start(by);
        if (problem is null)
        {
            try
            {
                problem = await Relay(socket, by, rate, shittiness);
            }
            finally
            {
                lock (_free)
                {
                    _talking = null;
                    _free[by.Id] = clock.GetUtcNow() + Pause;
                }
            }
        }
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var limit = new CancellationTokenSource(2000);
        try
        {
            await socket.CloseAsync(problem is null ? WebSocketCloseStatus.NormalClosure : (WebSocketCloseStatus)4000, problem, limit.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException) { /* The page is gone. */ }
    }

    private string? Start(User by)
    {
        lock (_free)
        {
            if (_talking is not null) return $"{_talking} is talking. Wait until the message is done.";
            var wait = _free.GetValueOrDefault(by.Id) - clock.GetUtcNow();
            if (wait > TimeSpan.Zero) return $"You can talk again in {Math.Ceiling(wait.TotalSeconds):0} seconds.";
            _talking = by.Name;
            return null;
        }
    }

    private async Task<string?> Relay(WebSocket socket, User by, int rate, int shittiness)
    {
        using var sound = new LiveSound(socket, clock);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/talk?name={Uri.EscapeDataString($"{by.Name} is talking")}&rate={rate}&shittiness={shittiness}") { Content = sound };
        request.Headers.ExpectContinue = true; // A busy engine says so before the sound is sent.
        try
        {
            using var answer = await http.CreateClient("engine").SendAsync(request);
            if (answer.StatusCode == HttpStatusCode.Conflict) return "The intercom is busy. Wait until the message is done.";
            answer.EnsureSuccessStatusCode();
        }
        catch (HttpRequestException e)
        {
            logger.LogWarning("Message not delivered: {Message}", e.Message);
            return "The sound engine does not answer. Try again in a moment.";
        }
        log.Write(by, "intercom", $"talked over the intercom for {Math.Ceiling(sound.Bytes / 2.0 / rate):0} seconds");
        return sound.TooLong ? "A message can be one minute at most." : null;
    }

    /// <summary>Passes every piece on as soon as it comes in. Ends at a text message, at a lost connection and after the longest time.</summary>
    private sealed class LiveSound(WebSocket socket, TimeProvider clock) : HttpContent
    {
        public long Bytes { get; private set; }
        public bool TooLong { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken stop)
        {
            var end = clock.GetUtcNow() + Longest;
            var buffer = new byte[16384];
            while (!TooLong)
            {
                ValueWebSocketReceiveResult piece;
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
                quiet.CancelAfter(2000); // A phone that walked out of the network does not say goodbye.
                try
                {
                    piece = await socket.ReceiveAsync(buffer.AsMemory(), quiet.Token);
                }
                catch (Exception e) when (e is WebSocketException or IOException || e is OperationCanceledException && !stop.IsCancellationRequested)
                {
                    return;
                }
                if (piece.MessageType != WebSocketMessageType.Binary) return;
                await stream.WriteAsync(buffer.AsMemory(0, piece.Count), stop);
                await stream.FlushAsync(stop);
                Bytes += piece.Count;
                TooLong = clock.GetUtcNow() >= end;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
