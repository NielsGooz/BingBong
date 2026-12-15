namespace BingBong.Engine;

/// <summary>
/// One zone. Chain in phase 1: source, pause, limiter, meters.
/// Equaliser, ducking and the intercom bus go between pause and limiter.
/// Render runs on the audio thread: no allocations, no locks, no I/O.
/// </summary>
public sealed class Mixer(Ring source, bool live, int prebufferSamples)
{
    private readonly Limiter _limiter = new();
    private Ramp _pause = new(0);
    private Ramp _fill = new(0);
    private bool _primed;
    private long _levels;
    private int _peak;
    private long _underruns;

    /// <summary>Written by any thread, read once per frame.</summary>
    public volatile bool Paused;

    public bool Sounding => _primed;
    public long Underruns => Volatile.Read(ref _underruns);
    public float LimiterGain => _limiter.Gain;

    public void Render(Span<float> frame)
    {
        // A live source with too little left fades out on its last 40 ms instead of breaking off.
        if (_primed && source.Count < Audio.Frame * 2)
        {
            _primed = false;
            _underruns++;
        }
        else if (!_primed && source.Count >= prebufferSamples) _primed = true;

        var paused = Paused;
        _pause.To(paused ? 0 : 1);
        _fill.To(_primed ? 1 : 0);

        // Live radio keeps running while paused, so resume is live. A file waits where it was.
        var hold = paused && !live && _pause.Value == 0;
        if (hold || (!_primed && _fill.Value == 0) || !source.Read(frame)) frame.Clear();
        _fill.Apply(frame);
        _pause.Apply(frame);
        _limiter.Process(frame);
        Measure(frame);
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

    /// <summary>Mean of the rectified signal per channel and the highest peak, of the last frame.</summary>
    public (float Left, float Right, float Peak) Levels
    {
        get
        {
            var both = Volatile.Read(ref _levels);
            return (BitConverter.Int32BitsToSingle((int)(both >> 32)), BitConverter.Int32BitsToSingle((int)both), BitConverter.Int32BitsToSingle(Volatile.Read(ref _peak)));
        }
    }
}
