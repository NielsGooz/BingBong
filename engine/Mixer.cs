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
    /// <summary>Seconds of a live stream kept in hand. Covers most network hiccups.</summary>
    public const double Target = 2;
    private readonly Resampler _resampler = new();
    private double _inHand = Target;
    private double _speed = 1;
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
    /// <summary>Seconds in the buffer, averaged over about 10 s.</summary>
    public double InHand => Volatile.Read(ref _inHand);
    /// <summary>How much faster than normal this source plays to keep its buffer at the target.</summary>
    public double Speed => Volatile.Read(ref _speed);
    internal bool Silent => _fader.Value == 0 || (!_primed && _fill.Value == 0);

    public void AddTo(Span<float> mix, Span<float> scratch, bool wanted, bool hold)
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
        if ((!_primed && _fill.Value == 0) || !Read(scratch))
        {
            if (!_primed) _fill.Cut();
            return;
        }
        _fill.Apply(scratch);
        _fader.Apply(scratch);
        for (var i = 0; i < mix.Length; i++) mix[i] += scratch[i];
    }

    private bool Read(Span<float> frame)
    {
        // A file has no clock of its own.
        if (!live) return ring.Read(frame);
        const double seconds = 1.0 / (Audio.Rate * Audio.Channels);
        // The average starts at the target and follows slowly, so bursts from the network do not move the speed.
        Volatile.Write(ref _inHand, _inHand + (ring.Count * seconds - _inHand) / (10 * Audio.FramesPerSecond));
        // A buffer that is 1 s off gets the full correction. A clock that is 0.01 % off settles at 0.05 s from the target.
        Volatile.Write(ref _speed, 1 + Math.Clamp((_inHand - Target) * Resampler.Limit, -Resampler.Limit, Resampler.Limit));
        return _resampler.Read(ring, frame, _speed);
    }
}

/// <summary>
/// One zone. Chain: source, equaliser, pause, ducking, sound effect or intercom, limiter, meters, volume.
/// So both sound while the music is paused, and the equaliser leaves them alone.
/// Render runs on the audio thread: no allocations, no locks, no I/O.
/// </summary>
public sealed class Mixer
{
    private const int PatienceFrames = 3 * Audio.FramesPerSecond;
    private const float Ducked = 0.2f; // -14 dB
    private readonly Equaliser _equaliser = new();
    private readonly Limiter _limiter = new();
    private readonly float[] _scratch = new float[Audio.Frame];
    private Ramp _pause = new(0);
    private Ramp _volume = new(0);
    private Ramp _duck = new(1);
    private volatile Shot? _shot;
    private volatile Voice? _voice;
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

    /// <summary>The sound effect of this moment.</summary>
    public Shot? Shot => _shot;
    /// <summary>Plays an effect over the music. False while another one is still playing, or someone talks.</summary>
    public bool Ring(Shot shot) => _voice is null && Interlocked.CompareExchange(ref _shot, shot, null) is null;

    /// <summary>The message that is on the air.</summary>
    public Voice? Voice => _voice;
    /// <summary>Opens the intercom. False while someone else talks. A person goes before a sound effect.</summary>
    public bool Open(Voice voice)
    {
        if (Interlocked.CompareExchange(ref _voice, voice, null) is not null) return false;
        _shot?.Stop();
        return true;
    }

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
        var shot = _shot;
        var voice = _voice;
        var alone = shot is null && voice is null;
        _duck.To(alone ? 1 : Ducked, alone ? Audio.Rate * 6 / 10 : Audio.Rate / 10);
        _duck.Apply(frame);
        if (shot is not null && !shot.AddTo(frame, _scratch)) _shot = null;
        if (voice is not null && !voice.AddTo(frame)) _voice = null;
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
