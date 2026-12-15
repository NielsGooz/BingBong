namespace BingBong.Engine;

/// <summary>A station has a Url. A playlist has Items, and Turn goes up to skip a song.</summary>
public sealed record Source(string Id, string? Url, Item[]? Items = null, bool Shuffle = false, int Turn = 0);

/// <summary>Starts and stops the decoders, so the mixer only ever sees ready ring buffers.</summary>
public sealed class Player(Mixer mixer, Library library, ILogger<Player> log) : BackgroundService
{
    private sealed record Playing(Source Source, Deck Deck, Decoder Decoder, Reel? Reel)
    {
        public long ReplacedAt { get; set; } = long.MaxValue;
        // The mixer looks for a new deck every 20 ms. One it has not picked up a second later, it never will.
        public bool Done => !Deck.InUse && Environment.TickCount64 - 1000 > ReplacedAt;
    }

    private readonly Lock _gate = new();
    private readonly List<Playing> _all = [];
    private Playing? _now;
    private bool _heard;
    private long _underruns;

    public Source? Source => _now?.Source;
    /// <summary>The text of the station, or the id of the song in a playlist.</summary>
    public string Title => _now?.Decoder.Title ?? "";
    public double InHand => _now?.Deck.InHand ?? 0;
    public double Speed => _now?.Deck.Speed ?? 1;
    public long Underruns => Volatile.Read(ref _underruns) + (_now?.Deck.Underruns ?? 0);

    /// <summary>off, connecting, on or lost.</summary>
    public string Signal
    {
        get
        {
            if (_now is not { } now) return "off";
            if (now.Deck.Primed)
            {
                _heard = true;
                return "on";
            }
            return _heard || now.Decoder.Restarts > 0 ? "lost" : "connecting";
        }
    }

    public void Tune(Source? source)
    {
        lock (_gate)
        {
            var old = _now is { } n && source is not null && n.Source.Id == source.Id && n.Source.Url == source.Url ? n : null;
            if (source is null && _now is null) return;
            if (old is not null && old.Source.Turn == source!.Turn)
            {
                // A changed playlist plays on, and follows the new list from the next song.
                old.Reel?.Set(source.Items!, source.Shuffle);
                return;
            }
            if (_now is not null)
            {
                Volatile.Write(ref _underruns, _underruns + _now.Deck.Underruns);
                _now.ReplacedAt = Environment.TickCount64;
            }
            _heard = false;
            if (source is null)
            {
                _now = null;
                mixer.Play(null);
                log.LogInformation("Source: none");
                return;
            }
            var live = source.Url is not null;
            var reel = live ? null : old?.Reel is { } before ? new Reel(before, old.Decoder.Title) : new Reel(source.Items!, source.Shuffle);
            reel?.Set(source.Items!, source.Shuffle);
            var ring = new Ring(Audio.Rate * Audio.Channels * 4);
            // A stream needs 1 s in hand against network hiccups. A file does not.
            var deck = new Deck(ring, live, live ? Audio.Rate * Audio.Channels : Audio.Frame * 4);
            _now = new(source, deck, new Decoder(source, reel, library, ring, log), reel);
            _all.Add(_now);
            _ = _now.Decoder.StartAsync(default);
            mixer.Play(deck);
            log.LogInformation("Source: {Id}", source.Id);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                List<Playing> done;
                lock (_gate)
                {
                    done = _all.FindAll(p => p.Done);
                    _all.RemoveAll(done.Contains);
                }
                foreach (var p in done) await Stop(p.Decoder);
            }
        }
        catch (OperationCanceledException) { /* Shutting down. */ }
        Playing[] rest;
        lock (_gate) rest = [.. _all];
        await Task.WhenAll(rest.Select(p => Stop(p.Decoder)));
    }

    private static async Task Stop(Decoder decoder)
    {
        await decoder.StopAsync(default);
        decoder.Dispose();
    }
}
