namespace BingBong.Engine;

/// <summary>Everything the API can set on the sound. Replaced as a whole, so the audio thread never sees half a change.</summary>
public sealed record Mix(bool Paused, float Volume, float[] Eq)
{
    public static readonly Mix Default = new(false, 0.7f, new float[Equaliser.Bands]);
}

/// <summary>One source that is playing, starting or fading out. Only the audio thread touches its gain.</summary>
public sealed class Deck(Ring ring, bool live, int prebufferSamples)
{
    private const int Fade = Audio.Rate / 4;
    private Ramp _fill = new(0);
    private Ramp _fader = new(1);
    private volatile bool _primed;
    private volatile bool _inUse;
    private long _underruns;

    public bool Primed => _primed;
    /// <summary>The mixer has picked this deck up and has not let go of it.</summary>
    public bool InUse
    {
        get => _inUse;
        internal set => _inUse = value;
    }

    public long Underruns => Volatile.Read(ref _underruns);
    internal bool Silent => _fader.Value == 0 || (!_primed && _fill.Value == 0);

    internal void AddTo(Span<float> mix, Span<float> scratch, bool wanted, bool hold)
    {
        // With too little left it fades out on its last 40 ms instead of breaking off.
        if (_primed && ring.Count < Audio.Frame * 3)
        {
            _primed = false;
            _underruns++;
        }
        else if (!_primed && ring.Count >= Math.Max(prebufferSamples, Audio.Frame * 4)) _primed = true;

        _fill.To(_primed ? 1 : 0);
        _fader.To(wanted ? 1 : 0, Fade);
        // Live radio keeps running while paused, so resume is live. A file waits where it was.
        if (hold && !live) return;
        if ((!_primed && _fill.Value == 0) || !ring.Read(scratch))
        {
            if (!_primed) _fill.Cut();
            return;
        }
        _fill.Apply(scratch);
        _fader.Apply(scratch);
        for (var i = 0; i < mix.Length; i++) mix[i] += scratch[i];
    }
}

/// <summary>
/// One zone. Chain: source, equaliser, pause, limiter, meters, volume.
/// Ducking and the intercom bus go between pause and limiter.
/// Render runs on the audio thread: no allocations, no locks, no I/O.
/// </summary>
public sealed class Mixer
{
    private const int PatienceFrames = 3 * Audio.FramesPerSecond;
    private readonly Equaliser _equaliser = new();
    private readonly Limiter _limiter = new();
    private readonly float[] _scratch = new float[Audio.Frame];
    private Ramp _pause = new(0);
    private Ramp _volume = new(0);
    private Deck? _current;
    private Deck? _previous;
    private int _waited;
    private volatile Deck? _wanted;
    private volatile Mix _mix = Mix.Default;
    private long _levels;
    private int _peak;

    public Mix Mix
    {
        get => _mix;
        set => _mix = value;
    }

    /// <summary>Changes to another source, or to silence. The old one plays until the new one has sound, for 3 s at most.</summary>
    public void Play(Deck? deck) => _wanted = deck;

    public void Render(Span<float> frame)
    {
        var mix = _mix;
        Change(_wanted);
        frame.Clear();
        var hold = mix.Paused && _pause.Value == 0;
        _current?.AddTo(frame, _scratch, true, hold);
        if (_previous is { } old)
        {
            old.AddTo(frame, _scratch, _current is { Primed: false } && _waited++ < PatienceFrames, hold);
            if (old.Silent)
            {
                old.InUse = false;
                _previous = null;
            }
        }
        _equaliser.Process(frame, mix.Eq);
        _pause.To(mix.Paused ? 0 : 1);
        _pause.Apply(frame);
        _limiter.Process(frame);
        Measure(frame);
        // Squared, so the knob feels even over its whole range.
        _volume.To(mix.Volume * mix.Volume);
        _volume.Apply(frame);
    }

    private void Change(Deck? wanted)
    {
        if (ReferenceEquals(wanted, _current)) return;
        if (_current is { Silent: false })
        {
            // Both are sounding: finish the running fade first, it takes 250 ms.
            if (_previous is not null) return;
            _previous = _current;
        }
        else if (_current is not null) _current.InUse = false;
        _current = wanted;
        if (wanted is not null) wanted.InUse = true;
        _waited = 0;
    }

    private void Measure(ReadOnlySpan<float> frame)
    {
        float left = 0, right = 0, peak = 0;
        for (var i = 0; i < frame.Length; i += 2)
        {
            float l = Math.Abs(frame[i]), r = Math.Abs(frame[i + 1]);
            left += l;
            right += r;
            peak = Math.Max(peak, Math.Max(l, r));
        }
        const float perChannel = Audio.Frame / 2;
        // Left and right travel in one 64-bit write, so a reader never sees half an update.
        Volatile.Write(ref _levels, (long)BitConverter.SingleToInt32Bits(left / perChannel) << 32 | (uint)BitConverter.SingleToInt32Bits(right / perChannel));
        Volatile.Write(ref _peak, BitConverter.SingleToInt32Bits(peak));
    }

    /// <summary>Mean of the rectified signal per channel and the highest peak, of the last frame, before the volume knob.</summary>
    public (float Left, float Right, float Peak) Levels
    {
        get
        {
            var both = Volatile.Read(ref _levels);
            return (BitConverter.Int32BitsToSingle((int)(both >> 32)), BitConverter.Int32BitsToSingle((int)both), BitConverter.Int32BitsToSingle(Volatile.Read(ref _peak)));
        }
    }
}
