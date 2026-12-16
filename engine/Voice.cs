using System.Runtime.InteropServices;

namespace BingBong.Engine;

/// <summary>
/// One message over the intercom: relay click, bing-bong, the voice through the effect chain, squelch, relay click.
/// Speech during the chime waits in the ring and is played after it, so the first word is never lost.
/// Listen runs on the thread of the request, AddTo on the audio thread. Everything is calculated before the audio thread sees it.
/// </summary>
public sealed class Voice
{
    /// <summary>Speech comes out this much later than it went in.</summary>
    public const double ChimeSeconds = 1.25;
    private const int Block = Audio.Frame / Audio.Channels;
    private const int Chime = (int)(ChimeSeconds * Audio.Rate);
    // A talker whose connection hangs must not keep the channel open.
    private const int PatienceBlocks = 2 * Audio.FramesPerSecond;
    private static readonly float[] Bell = MakeBell();
    private static readonly float[] Hum = MakeHum();
    private readonly float[] _bell = Bell, _hum = Hum; // Taken here, so the audio thread never builds them.

    private readonly Ring _speech = new(Audio.Rate * 4);
    private readonly float[] _in = new float[Block];
    private readonly Intercom _intercom;
    private readonly float _hissLevel, _humLevel, _burstLevel;
    private readonly int _burst;
    private Biquad _hissBand = Biquad.BandPass(2600, 0.4);
    private float _hiss;
    private uint _seed = 0x2545F491;
    private int _at, _dry, _tail = -1;
    private volatile bool _ended, _cut, _closed;

    public string Name { get; }

    /// <param name="name">Who talks. Shown on every page.</param>
    /// <param name="roughness">0 is an office lobby, 1 a train station in a storm.</param>
    public Voice(string name, float roughness)
    {
        Name = name;
        var r = roughness;
        _intercom = new(r);
        _hissLevel = 0.003f + 0.03f * r;
        _humLevel = 0.03f * r * r;
        _burstLevel = 0.04f + 0.2f * r;
        _burst = (int)((0.05 + 0.12 * r) * Audio.Rate);
    }

    /// <summary>Takes 16-bit mono sound until the talker lets go. A finished recording comes in faster than it is played, so then this waits.</summary>
    public async Task Listen(Stream body, int rate, CancellationToken stop)
    {
        var bytes = new byte[8192];
        var have = 0;
        // Between two samples the line is straight. What that does above 9 kHz, the chain filters out.
        double place = 0, step = (double)rate / Audio.Rate;
        float before = 0;
        var ready = new float[(int)(bytes.Length / 2 / step) + 2];
        while (await body.ReadAsync(bytes.AsMemory(have), stop) is > 0 and var read)
        {
            have += read;
            var count = Convert(MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, have & ~1)));
            while (!_speech.Write(ready.AsSpan(0, count)) && !_closed) await Task.Delay(20, stop);
            if ((have & 1) == 1) bytes[0] = bytes[have - 1];
            have &= 1;
        }

        int Convert(ReadOnlySpan<short> pcm)
        {
            var count = 0;
            foreach (var s in pcm)
            {
                var now = s / 32768f;
                for (; place < 1; place += step) ready[count++] = before + (now - before) * (float)place;
                place -= 1;
                before = now;
            }
            return count;
        }
    }

    /// <summary>The talker let go. What is still in the ring is played first.</summary>
    public void End() => _ended = true;

    /// <summary>Stops in the middle of a word, and closes the channel as usual.</summary>
    public void Cut() => _cut = true;

    /// <summary>Returns false when the channel is closed.</summary>
    public bool AddTo(Span<float> mix)
    {
        if (_tail < 0 && _cut) _tail = 0;
        if (_tail < 0 && _at >= Chime)
        {
            // The order matters: whatever was written before the end is seen here.
            var ended = _ended;
            if (_speech.Read(_in)) _dry = 0;
            else
            {
                _in.AsSpan().Clear();
                if (ended || ++_dry > PatienceBlocks) _tail = 0;
            }
        }
        for (var i = 0; i < Block; i++, _at++)
        {
            float y = 0;
            if (_at < _bell.Length) y += _bell[_at];
            var open = _tail < 0;
            if (_at >= Chime) y += _intercom.Next(open ? _in[i] : 0);
            // xorshift: white noise without allocations or tables.
            _seed ^= _seed << 13;
            _seed ^= _seed >> 17;
            _seed ^= _seed << 5;
            var noise = (float)_hissBand.Next((int)_seed / 2147483648f);
            var level = open ? _hissLevel : _tail < _burst ? _burstLevel : 0;
            _hiss += (level - _hiss) * 0.004f; // 5 ms
            y += noise * _hiss + (open ? _hum[_at % _hum.Length] * _humLevel * Math.Min(1, _at / 4800f) : 0);
            if (!open && ++_tail - _burst is >= 0 and < 400 and var k) y += Click(k);
            mix[i * 2] += y;
            mix[i * 2 + 1] += y;
        }
        _closed = _tail >= _burst + Audio.Rate / 20;
        return !_closed;
    }

    /// <summary>The relay: a short thump that dies out within 8 ms.</summary>
    private static float Click(int i) => 0.25f * MathF.Exp(-i / 60f) * MathF.Sin(i * 0.16f);

    private static float[] MakeBell()
    {
        // Longer than the chime: the last note rings on under the first word.
        var bell = new float[Audio.Rate * 5 / 2];
        for (var i = 0; i < 400; i++) bell[i] = Click(i);
        foreach (var (hz, at) in ((double, double)[])[(659.26, 0.06), (523.25, 0.56)])
            foreach (var (ratio, level) in ((double, double)[])[(1, 0.3), (2, 0.09), (3.01, 0.05), (4.2, 0.02)])
                for (var i = (int)(at * Audio.Rate); i < bell.Length; i++)
                {
                    var t = i / (double)Audio.Rate - at;
                    bell[i] += (float)(level * Math.Min(1, t / 0.006) * Math.Exp(-t * ratio / 0.34) * Math.Min(1, (bell.Length - i) / 4800.0) * Math.Sin(2 * Math.PI * hz * ratio * t));
                }
        return bell;
    }

    // One period of 50 Hz with its overtones.
    private static float[] MakeHum()
    {
        (double Ratio, double Level)[] tones = [(1, 1), (2, 0.5), (3, 0.35), (5, 0.15)];
        return [.. Enumerable.Range(0, Audio.Rate / 50).Select(i => (float)tones.Sum(h => h.Level * Math.Sin(2 * Math.PI * h.Ratio * i * 50 / Audio.Rate)))];
    }
}

/// <summary>
/// The sound of the intercom, for one voice. Gate and level, band-pass, horn, compressor, soft clipping,
/// 8 kHz sampling without a filter (the aliasing is the point), fewer bits, and the cone of a small speaker.
/// </summary>
public sealed class Intercom
{
    private const float Wanted = 0.5f;
    private readonly float _threshold, _slope, _makeup, _drive, _full, _steps, _rate;
    private Biquad _low1, _low2, _high1, _high2, _horn, _cone;
    private float _envelope, _average, _loud = 0.03f, _gate, _squash, _phase = 1, _held;
    private int _open;

    public Intercom(float roughness)
    {
        float Mix(float a, float b) => a + (b - a) * roughness;
        double low = Mix(110, 480), high = 9000 * Math.Pow(2700.0 / 9000, roughness);
        // Two filters in a row with these widths make one flat filter of 24 dB per octave.
        (_low1, _low2) = (Biquad.HighPass(low, 0.541), Biquad.HighPass(low, 1.307));
        (_high1, _high2) = (Biquad.LowPass(high, 0.541), Biquad.LowPass(high, 1.307));
        _horn = Biquad.Peak(1200, Mix(0.8f, 3.5f), Mix(0, 13));
        _cone = Biquad.LowPass(high * 1.4, 0.707);
        _threshold = MathF.Pow(10, Mix(-14, -46) / 20);
        _slope = 1 - 1 / Mix(3, 20);
        _makeup = Wanted / Squeeze(Wanted);
        _drive = Mix(0.6f, 6);
        _full = MathF.Tanh(_drive);
        _rate = 32000 * MathF.Pow(8000f / 32000, Math.Min(1, roughness * 1.6f)) / Audio.Rate;
        _steps = MathF.Pow(2, Mix(14, 5) - 1);
    }

    private float Squeeze(float level) => level <= _threshold ? level : level * MathF.Pow(level / _threshold, -_slope);

    public float Next(float x)
    {
        var loud = Math.Abs(x);
        _envelope += (loud - _envelope) * (loud > _envelope ? 0.02f : 0.0004f);
        // Learns how loud this talker is, so a soft and a loud voice come out the same. From an average over 40 ms, because a tap
        // on the phone is loud but short. Forgets slowly, in half a minute.
        _average += (loud - _average) * 0.0005f;
        _loud = Math.Max(0.02f, _loud + (_average * 2 - _loud) * (_average * 2 > _loud ? 0.0007f : 0.0000007f));
        // Closes for anything 14 dB below the voice. Otherwise the compressor lifts the room up in every pause, and with the
        // speaker in the same room the message would go round and round.
        if (_envelope > Math.Max(0.003f, _loud * 0.2f)) _open = Audio.Rate * 3 / 20;
        else if (_open > 0) _open--;
        _gate += ((_open > 0 ? 1 : 0) - _gate) * (_open > 0 ? 0.01f : 0.0008f);
        double y = x * _gate * Wanted / _loud;

        y = _horn.Next(_high2.Next(_high1.Next(_low2.Next(_low1.Next(y)))));
        var level = (float)Math.Abs(y);
        _squash += (level - _squash) * (level > _squash ? 0.007f : 0.00023f);
        var z = (float)y * (_squash <= _threshold ? 1 : MathF.Pow(_squash / _threshold, -_slope)) * _makeup;
        z = MathF.Tanh(z * _drive) / _full;
        _phase += _rate;
        if (_phase >= 1)
        {
            _phase -= 1;
            _held = MathF.Round(z * _steps) / _steps;
        }
        return (float)_cone.Next(_held) * 0.6f;
    }
}

/// <summary>One second-order filter, the usual RBJ forms.</summary>
public struct Biquad
{
    private double _b0, _b1, _b2, _a1, _a2, _s1, _s2;

    private static Biquad Make(double hz, double q, double gain, Func<double, double, double, (double, double, double, double, double, double)> form)
    {
        var w = 2 * Math.PI * hz / Audio.Rate;
        var (b0, b1, b2, a0, a1, a2) = form(Math.Cos(w), Math.Sin(w) / (2 * q), Math.Pow(10, gain / 40));
        return new() { _b0 = b0 / a0, _b1 = b1 / a0, _b2 = b2 / a0, _a1 = a1 / a0, _a2 = a2 / a0 };
    }

    public static Biquad LowPass(double hz, double q) => Make(hz, q, 0, (c, a, _) => ((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + a, -2 * c, 1 - a));
    public static Biquad HighPass(double hz, double q) => Make(hz, q, 0, (c, a, _) => ((1 + c) / 2, -1 - c, (1 + c) / 2, 1 + a, -2 * c, 1 - a));
    public static Biquad BandPass(double hz, double q) => Make(hz, q, 0, (c, a, _) => (a, 0, -a, 1 + a, -2 * c, 1 - a));
    public static Biquad Peak(double hz, double q, double gain) => Make(hz, q, gain, (c, a, g) => (1 + a * g, -2 * c, 1 - a * g, 1 + a / g, -2 * c, 1 - a / g));

    public double Next(double x)
    {
        var y = _b0 * x + _s1;
        _s1 = _b1 * x - _a1 * y + _s2;
        _s2 = _b2 * x - _a2 * y;
        // Values near zero are very slow to calculate with.
        if (Math.Abs(_s1) < 1e-18) _s1 = 0;
        if (Math.Abs(_s2) < 1e-18) _s2 = 0;
        return y;
    }
}
