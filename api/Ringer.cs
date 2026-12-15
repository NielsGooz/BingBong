using System.Net;
using Microsoft.EntityFrameworkCore;

namespace BingBong.Api;

/// <summary>Plays sound effects: by hand, and the alarms of the week plan on their minute.</summary>
public sealed class Ringer(IHttpClientFactory http, IDbContextFactory<Db> db, Library library, Radio radio, ActivityLog log, TimeProvider clock, ILogger<Ringer> logger) : BackgroundService
{
    /// <summary>After an effect the same person waits this long, so nobody can keep the speaker busy.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);
    private static readonly User Plan = new() { Name = "Week plan" };
    private readonly Dictionary<int, DateTimeOffset> _free = [];

    public async Task Play(User by, string id)
    {
        var effect = library.Effect(id) ?? throw new Refused("This sound no longer exists.", 404);
        var now = clock.GetUtcNow();
        lock (_free)
        {
            if (_free.TryGetValue(by.Id, out var free) && free > now) throw new Refused($"You can play the next sound in {Math.Ceiling((free - now).TotalSeconds):0} seconds.", 429);
            // Taken before the request, so ten quick clicks are one effect.
            _free[by.Id] = now + TimeSpan.FromSeconds(effect.Seconds) + Pause;
        }
        try
        {
            await Send(effect);
        }
        catch
        {
            lock (_free) _free.Remove(by.Id);
            throw;
        }
        log.Write(by, "effect", $"played {effect.Title}");
    }

    public async Task Stop()
    {
        try
        {
            using var answer = await http.CreateClient("engine").PostAsync("/hush", null);
            answer.EnsureSuccessStatusCode();
        }
        catch (HttpRequestException)
        {
            throw new Refused("The sound engine does not answer. Try again in a moment.", 503);
        }
    }

    private async Task Send(SoundView effect)
    {
        using var limit = new CancellationTokenSource(5000);
        try
        {
            using var answer = await http.CreateClient("engine").PostAsJsonAsync("/play", new { id = effect.Id }, limit.Token);
            if (answer.StatusCode == HttpStatusCode.Conflict) throw new Refused("Another sound is playing. Wait until it is done.", 409);
            answer.EnsureSuccessStatusCode();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            throw new Refused("The sound engine does not answer. Try again in a moment.", 503);
        }
    }

    // ---------------------------------------------------------------- alarms

    private long Minute => clock.GetUtcNow().ToUnixTimeSeconds() / 60;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // After a restart the running minute still counts, unless its alarms rang already.
        var last = Math.Max(Remembered(), Minute - 1);
        List<Alarm> waiting = [];
        var since = 0L;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var now = Minute;
                // A clock that is set back a little must not ring twice.
                if (now > last || last - now > 60)
                {
                    last = now;
                    var due = radio.AlarmsNow();
                    if (due.Length > 0)
                    {
                        Remember(now);
                        waiting.AddRange(due);
                        since = now;
                    }
                }
                // An alarm that finds the speaker busy or the engine away tries again, for two minutes at most.
                if (now - since >= 2) waiting.Clear();
                if (waiting.Count > 0)
                {
                    if (library.Effect(waiting[0].EffectId) is { } effect)
                    {
                        await Send(effect);
                        log.Write(Plan, "alarm", $"rang {effect.Title}");
                    }
                    waiting.RemoveAt(0);
                }
            }
            catch (Refused e)
            {
                logger.LogWarning("Alarm waits: {Message}", e.Message);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Alarms");
            }
            try
            {
                await Task.Delay(250, stop);
            }
            catch (OperationCanceledException) { /* Shutting down. */ }
        }
    }

    private long Remembered()
    {
        using var d = db.CreateDbContext();
        return d.Settings.Find("rang") is { } s && long.TryParse(s.Value, out var m) && m - Minute <= 60 ? m : 0;
    }

    private void Remember(long minute)
    {
        using var d = db.CreateDbContext();
        if (d.Settings.Find("rang") is { } s) s.Value = $"{minute}";
        else d.Settings.Add(new Setting { Id = "rang", Value = $"{minute}" });
        d.SaveChanges();
    }
}
