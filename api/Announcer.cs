using System.Net;
using Microsoft.AspNetCore.SignalR;

namespace BingBong.Api;

public sealed record Announcement(string Id, string Who, string Text);

/// <summary>
/// Typed text, spoken over the intercom. The voice is made while the sender waits, so a problem is known at once.
/// Then the messages play one after the other, and wait while someone talks.
/// </summary>
// ponytail: the queue is in memory, so a restart forgets it. Store it if announcements get planned ahead.
public sealed class Announcer(IHttpClientFactory http, IHubContext<RadioHub> hub, ActivityLog log, TimeProvider clock, ILogger<Announcer> logger) : BackgroundService
{
    public const int Longest = 300, Room = 10, PerMinute = 3;
    private const int Rate = 24000; // What the voices make.
    private static readonly TimeSpan Stale = TimeSpan.FromMinutes(5);
    public static readonly string[] Voices = ["noor", "daan", "heart", "michael"];

    private sealed record Item(Announcement View, byte[] Sound, int Shittiness, DateTimeOffset Until, CancellationTokenSource Gone);
    private readonly List<Item> _items = [];
    private readonly Dictionary<int, List<DateTimeOffset>> _sent = [];
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _new = new(0);

    /// <summary>The one that plays comes first.</summary>
    public Announcement[] Waiting
    {
        get
        {
            lock (_gate) return [.. _items.Select(i => i.View)];
        }
    }

    public async Task Add(User by, string text, string voice, int shittiness)
    {
        text = text?.Trim() ?? "";
        if (text.Length is 0 or > Longest) throw new Refused($"An announcement has 1 to {Longest} characters.");
        if (!Voices.Contains(voice) || shittiness is < 0 or > 100) throw new Refused("This voice does not exist.");
        var now = clock.GetUtcNow();
        List<DateTimeOffset> mine;
        lock (_gate)
        {
            if (_items.Count >= Room) throw new Refused("Too many announcements are waiting. Try again in a moment.", 429);
            if (!_sent.TryGetValue(by.Id, out mine!)) _sent[by.Id] = mine = [];
            mine.RemoveAll(t => now - t >= TimeSpan.FromMinutes(1));
            if (mine.Count >= PerMinute) throw new Refused($"You can announce again in {Math.Ceiling((mine[0].AddMinutes(1) - now).TotalSeconds):0} seconds.", 429);
            mine.Add(now); // Taken before the voice is made, so quick clicks count too.
        }
        byte[] sound;
        try
        {
            sound = await Speak(text, voice);
        }
        catch
        {
            lock (_gate) mine.Remove(now);
            throw;
        }
        lock (_gate) _items.Add(new(new(Guid.NewGuid().ToString("N"), by.Name, text), sound, shittiness, clock.GetUtcNow() + Stale, new()));
        log.Write(by, "announce", $"announced: {text}");
        _new.Release();
        await Tell();
    }

    /// <summary>Takes it off the list. If it plays already, it stops.</summary>
    public async Task Remove(User by, string id)
    {
        lock (_gate)
        {
            var item = _items.Find(i => i.View.Id == id) ?? throw new Refused("This announcement was played already.", 404);
            _items.Remove(item);
            item.Gone.Cancel();
            log.Write(by, "announce", $"stopped the announcement of {item.View.Who}");
        }
        await Tell();
    }

    private Task Tell() => hub.Clients.All.SendAsync("announcements", Waiting);

    private async Task<byte[]> Speak(string text, string voice)
    {
        using var limit = new CancellationTokenSource(55_000); // 300 characters can take 20 s or more on a slow computer. nginx gives up after 60.
        try
        {
            using var ask = JsonContent.Create(new { text, voice });
            await ask.LoadIntoBufferAsync(); // Python's small web server needs to know the length.
            using var answer = await http.CreateClient("tts").PostAsync("/speak", ask, limit.Token);
            if (answer.StatusCode == HttpStatusCode.UnprocessableEntity) throw new Refused("There is nothing to say in this text.");
            return await answer.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync(limit.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning("No voice: {Message}", e.Message);
            throw new Refused("The voice does not answer. Try again in a moment.", 503);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await _new.WaitAsync(stop);
                Item? item;
                lock (_gate) item = _items.FirstOrDefault();
                if (item is null) continue; // Removed before its turn.
                using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, item.Gone.Token);
                try
                {
                    while (!await Play(item, either.Token) && clock.GetUtcNow() < item.Until) await Task.Delay(250, either.Token);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { /* Someone took it off the list. */ }
                lock (_gate) _items.Remove(item);
                await Tell();
            }
        }
        catch (OperationCanceledException) { /* Shutting down. */ }
    }

    /// <summary>Ends when the last word was played. False when it has to be tried again.</summary>
    private async Task<bool> Play(Item item, CancellationToken stop)
    {
        var name = Uri.EscapeDataString($"Announcement by {item.View.Who}");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/talk?name={name}&rate={Rate}&shittiness={item.Shittiness}") { Content = new ByteArrayContent(item.Sound) };
        request.Headers.ExpectContinue = true; // A busy engine says so before the sound is sent.
        try
        {
            using var answer = await http.CreateClient("engine").SendAsync(request, stop);
            return answer.IsSuccessStatusCode;
        }
        catch (HttpRequestException e)
        {
            logger.LogWarning("Announcement waits: {Message}", e.Message);
            return false;
        }
    }
}
