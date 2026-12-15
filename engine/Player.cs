namespace BingBong.Engine;

public sealed record Source(string Id, string Url);

/// <summary>Starts and stops the decoders, so the mixer only ever sees ready ring buffers.</summary>
public sealed class Player(Mixer mixer, ILogger<Player> log) : BackgroundService
{
    private sealed record Playing(Source Source, Deck Deck, Decoder Decoder)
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
            if (source == _now?.Source) return;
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
            var live = Decoder.IsLive(source.Url);
            var ring = new Ring(Audio.Rate * Audio.Channels * 4);
            // A stream needs 1 s in hand against network hiccups. A file does not.
            var deck = new Deck(ring, live, live ? Audio.Rate * Audio.Channels : Audio.Frame * 4);
            _now = new(source, deck, new Decoder(source.Id, source.Url, ring, log));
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
