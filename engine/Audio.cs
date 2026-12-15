namespace BingBong.Engine;

/// <summary>48 kHz, stereo, interleaved float32, in frames of 20 ms.</summary>
public static class Audio
{
    public const int Rate = 48000;
    public const int Channels = 2;
    public const int FramesPerSecond = 50;
    public const int Frame = Rate / FramesPerSecond * Channels;
    public const int RampSamples = Rate * 30 / 1000;
}

/// <summary>Ring buffer for one writer thread and one reader thread. No locks, no allocations.</summary>
public sealed class Ring
{
    private readonly float[] _data;
    private readonly int _mask;
    private long _written;
    private long _read;

    public Ring(int minimumSamples)
    {
        _data = new float[System.Numerics.BitOperations.RoundUpToPowerOf2((uint)minimumSamples)];
        _mask = _data.Length - 1;
    }

    public int Count => (int)(Volatile.Read(ref _written) - Volatile.Read(ref _read));
    public int Free => _data.Length - Count;

    /// <summary>Writes everything or nothing, so a full buffer never splits a stereo pair.</summary>
    public bool Write(ReadOnlySpan<float> source)
    {
        if (Free < source.Length) return false;
        var at = (int)(_written & _mask);
        var first = Math.Min(source.Length, _data.Length - at);
        source[..first].CopyTo(_data.AsSpan(at));
        source[first..].CopyTo(_data);
        Volatile.Write(ref _written, _written + source.Length);
        return true;
    }

    public bool Read(Span<float> target)
    {
        if (Count < target.Length) return false;
        var at = (int)(_read & _mask);
        var first = Math.Min(target.Length, _data.Length - at);
        _data.AsSpan(at, first).CopyTo(target);
        _data.AsSpan(0, target.Length - first).CopyTo(target[first..]);
        Volatile.Write(ref _read, _read + target.Length);
        return true;
    }

    /// <summary>Reader side only.</summary>
    public void Clear() => Volatile.Write(ref _read, Volatile.Read(ref _written));
}

/// <summary>Linear gain ramp of 30 ms, so a change never clicks.</summary>
public struct Ramp(float value)
{
    private float _target = value;
    private float _step;
    private int _left;
    public float Value { get; private set; } = value;

    public void To(float target)
    {
        if (target == _target) return;
        _target = target;
        _left = Audio.RampSamples;
        _step = (target - Value) / _left;
    }

    public void Apply(Span<float> frame)
    {
        if (_left == 0 && Value == 1) return;
        for (var i = 0; i < frame.Length; i += 2)
        {
            if (_left > 0) Value = --_left == 0 ? _target : Value + _step;
            frame[i] *= Value;
            frame[i + 1] *= Value;
        }
    }
}

/// <summary>
/// Look-ahead peak limiter, 5 ms. The gain is the moving average of a sliding minimum over the same window,
/// so the output cannot pass the ceiling and the gain never jumps.
/// </summary>
public sealed class Limiter
{
    public const float Ceiling = 0.891f; // -1 dBFS
    private const int Window = Audio.Rate * 5 / 1000;
    private const float Release = 1f / (Audio.Rate * 0.15f);
    private readonly float[] _delay = new float[Window * 2];
    private readonly float[] _average = new float[Window];
    private readonly float[] _minimum = new float[Window]; // monotonic queue: values
    private readonly long[] _minimumAt = new long[Window]; // monotonic queue: positions
    private long _head, _tail, _n;
    private double _sum = Window;
    private float _envelope = 1;

    public Limiter() => Array.Fill(_average, 1);

    /// <summary>Lowest gain of the last frame. 1 means the limiter did nothing.</summary>
    public float Gain { get; private set; } = 1;

    public void Process(Span<float> frame)
    {
        var lowest = 1f;
        for (var i = 0; i < frame.Length; i += 2)
        {
            float left = frame[i], right = frame[i + 1];
            // A broken decoder must not poison the filter state for good.
            if (!float.IsFinite(left)) left = 0;
            if (!float.IsFinite(right)) right = 0;
            var peak = Math.Max(Math.Abs(left), Math.Abs(right));
            var wanted = peak > Ceiling ? Ceiling / peak : 1f;

            while (_tail > _head && _minimumAt[_head % Window] <= _n - Window) _head++;
            while (_tail > _head && _minimum[(_tail - 1) % Window] >= wanted) _tail--;
            _minimum[_tail % Window] = wanted;
            _minimumAt[_tail++ % Window] = _n;

            _envelope = Math.Min(_minimum[_head % Window], _envelope + (1 - _envelope) * Release);
            var at = (int)(_n % Window);
            _sum += _envelope - _average[at];
            _average[at] = _envelope;

            // The sample leaving the delay is Window - 1 samples old.
            var old = (int)((_n + 1) % Window) * 2;
            _delay[at * 2] = left;
            _delay[at * 2 + 1] = right;
            var gain = (float)Math.Min(1, _sum / Window);
            frame[i] = _delay[old] * gain;
            frame[i + 1] = _delay[old + 1] * gain;
            if (gain < lowest) lowest = gain;
            _n++;
        }
        Gain = lowest;
    }
}
