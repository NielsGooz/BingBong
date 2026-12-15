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

    /// <summary>Samples ever written and ever read. Marks a place in the sound.</summary>
    public long Written => Volatile.Read(ref _written);
    public long Consumed => Volatile.Read(ref _read);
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

/// <summary>
/// Reads a ring slightly faster or slower than real time. A station's clock and ours never agree exactly,
/// so without this a buffer runs empty or full after some hours.
/// Windowed sinc, 32 points. It looks back only, so it takes exactly as much from the ring as it plays.
/// </summary>
public sealed class Resampler
{
    private const int Taps = 32;
    private const int Phases = 512;
    /// <summary>Largest change of speed. 0.2 % is 3.5 cents, far below what anyone hears.</summary>
    public const double Limit = 0.002;
    private const int MostPerFrame = Audio.Frame / Audio.Channels + 4;
    private static readonly float[] Table = Build();
    // Taken here, so the table is built by whoever makes a resampler and never on the audio thread.
    private readonly float[] _table = Table;
    private readonly float[] _in = new float[(Taps + MostPerFrame) * Audio.Channels];
    private double _at;

    private static float[] Build()
    {
        var table = new float[(Phases + 1) * Taps];
        for (var p = 0; p <= Phases; p++)
        {
            double sum = 0;
            var row = table.AsSpan(p * Taps, Taps);
            for (var i = 0; i < Taps; i++)
            {
                var x = i - (Taps / 2 - 1) - (double)p / Phases;
                var w = x / (Taps / 2);
                // Blackman window around the sinc.
                var window = Math.Abs(w) >= 1 ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * w) + 0.08 * Math.Cos(2 * Math.PI * w);
                var v = (x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x)) * window;
                row[i] = (float)v;
                sum += v;
            }
            for (var i = 0; i < Taps; i++) row[i] /= (float)sum;
        }
        return table;
    }

    /// <summary>Fills the frame, or returns false and takes nothing. Speed 1.001 plays 0.1 % faster.</summary>
    public bool Read(Ring ring, Span<float> frame, double speed)
    {
        var count = frame.Length / Audio.Channels;
        var end = _at + count * speed;
        var take = (int)end;
        if (!ring.Read(_in.AsSpan(Taps * Audio.Channels, take * Audio.Channels))) return false;
        for (var i = 0; i < count; i++)
        {
            var place = _at + i * speed;
            var whole = (int)place;
            var fine = (place - whole) * Phases;
            var phase = (int)fine;
            var between = (float)(fine - phase);
            var from = _in.AsSpan(whole * Audio.Channels, Taps * Audio.Channels);
            ReadOnlySpan<float> a = _table.AsSpan(phase * Taps, Taps), b = _table.AsSpan((phase + 1) * Taps, Taps);
            float left = 0, right = 0;
            for (var t = 0; t < Taps; t++)
            {
                var k = a[t] + (b[t] - a[t]) * between;
                left += from[t * 2] * k;
                right += from[t * 2 + 1] * k;
            }
            frame[i * 2] = left;
            frame[i * 2 + 1] = right;
        }
        _in.AsSpan(take * Audio.Channels, Taps * Audio.Channels).CopyTo(_in);
        _at = end - take;
        return true;
    }
}

/// <summary>Linear gain ramp, 30 ms unless asked otherwise, so a change never clicks.</summary>
public struct Ramp(float value)
{
    private float _target = value;
    private float _step;
    private int _left;
    public float Value { get; private set; } = value;

    public void To(float target, int samples = Audio.RampSamples)
    {
        if (target == _target) return;
        _target = target;
        _left = samples;
        _step = (target - Value) / _left;
    }

    /// <summary>Jumps, for when there is nothing left to hear.</summary>
    public void Cut()
    {
        Value = _target = 0;
        _left = 0;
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

/// <summary>Ten peaking filters in series, the usual RBJ form. Gains move to a new setting in 30 ms, sample by sample.</summary>
public sealed class Equaliser
{
    public const int Bands = 10;
    public const float Max = 12;
    private static readonly double[] Hz = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    private const double Q = 1.41;
    private readonly Band[] _bands = new Band[Bands];

    private struct Band
    {
        public double Cos, Alpha, B0, B1, B2, A1, A2, L1, L2, R1, R2;
        public float Gain, Target, Step;
        public int Left;

        public void Tune()
        {
            var a = Math.Pow(10, Gain / 40);
            var a0 = 1 + Alpha / a;
            B0 = (1 + Alpha * a) / a0;
            B2 = (1 - Alpha * a) / a0;
            A1 = B1 = -2 * Cos / a0;
            A2 = (1 - Alpha / a) / a0;
        }
    }

    public Equaliser()
    {
        for (var i = 0; i < Bands; i++)
        {
            var w = 2 * Math.PI * Hz[i] / Audio.Rate;
            _bands[i].Cos = Math.Cos(w);
            _bands[i].Alpha = Math.Sin(w) / (2 * Q);
            _bands[i].Tune();
        }
    }

    public void Process(Span<float> frame, float[] gains)
    {
        for (var i = 0; i < Bands; i++)
        {
            ref var b = ref _bands[i];
            if (gains[i] != b.Target)
            {
                b.Target = gains[i];
                b.Left = Audio.RampSamples;
                b.Step = (b.Target - b.Gain) / Audio.RampSamples;
            }
            var at = 0;
            for (; b.Left > 0 && at < frame.Length; at += Audio.Channels)
            {
                b.Gain = --b.Left == 0 ? b.Target : b.Gain + b.Step;
                b.Tune();
                Run(ref b, frame.Slice(at, Audio.Channels));
            }
            Run(ref b, frame[at..]);
        }
    }

    private static void Run(ref Band b, Span<float> s)
    {
        double l1 = b.L1, l2 = b.L2, r1 = b.R1, r2 = b.R2;
        for (var i = 0; i < s.Length; i += 2)
        {
            double x = s[i], y = b.B0 * x + l1;
            l1 = b.B1 * x - b.A1 * y + l2;
            l2 = b.B2 * x - b.A2 * y;
            s[i] = (float)y;
            x = s[i + 1];
            y = b.B0 * x + r1;
            r1 = b.B1 * x - b.A1 * y + r2;
            r2 = b.B2 * x - b.A2 * y;
            s[i + 1] = (float)y;
        }
        (b.L1, b.L2, b.R1, b.R2) = (Settle(l1), Settle(l2), Settle(r1), Settle(r2));
    }

    // Values near zero are very slow to calculate with, and NaN would never leave the filter.
    private static double Settle(double v) => Math.Abs(v) > 1e-18 && double.IsFinite(v) ? v : 0;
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
