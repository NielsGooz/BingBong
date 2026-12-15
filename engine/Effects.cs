namespace BingBong.Engine;

/// <summary>One sound effect, complete in memory, so it starts at once. Only the audio thread moves through it.</summary>
public sealed class Shot(string id, float[] samples)
{
    private const float Peak = 0.7f;
    private Ramp _gain = new(1);
    private int _at;
    private volatile bool _stopped;

    public string Id => id;
    public void Stop() => _stopped = true;

    /// <summary>Returns false when there is nothing left to hear.</summary>
    public bool AddTo(Span<float> mix, Span<float> scratch)
    {
        if (_stopped) _gain.To(0);
        var count = Math.Min(scratch.Length, samples.Length - _at);
        if (count <= 0 || _gain.Value == 0) return false;
        scratch.Clear();
        samples.AsSpan(_at, count).CopyTo(scratch);
        _at += count;
        _gain.Apply(scratch);
        for (var i = 0; i < mix.Length; i++) mix[i] += scratch[i];
        return true;
    }

    /// <summary>Brings the highest peak to the same level for every effect, and takes the click off both ends. False when it is silent.</summary>
    public static bool Level(float[] samples)
    {
        float peak = 0;
        foreach (ref var s in samples.AsSpan())
        {
            if (!float.IsFinite(s)) s = 0;
            peak = Math.Max(peak, Math.Abs(s));
        }
        if (peak < 0.003f) return false;
        const int edge = Audio.Rate / 200 * Audio.Channels;
        for (var i = 0; i < samples.Length; i++) samples[i] *= Peak / peak * Math.Min(1f, Math.Min(i / 2 * 2, (samples.Length - 1 - i) / 2 * 2) / (float)edge);
        return true;
    }
}

/// <summary>The built-in sound effects. Calculated here, so there is no recording with rights attached.</summary>
public static class Chimes
{
    private readonly record struct Partial(double Ratio, double Level, double Decay);

    private static readonly Partial[] Tube = [new(1, 0.5, 2.4), new(2, 1, 1.9), new(3.01, 0.5, 1.2), new(4.17, 0.3, 0.7), new(5.43, 0.2, 0.45), new(6.79, 0.1, 0.3)];
    private static readonly Partial[] Metal = [new(1, 1, 0.5), new(1.51, 0.7, 0.4), new(2.34, 0.5, 0.25), new(3.11, 0.35, 0.15), new(4.27, 0.2, 0.08)];
    private static readonly Partial[] Plate =
        [new(1, 1, 2.6), new(1.006, 0.8, 2.5), new(1.48, 0.6, 2), new(2.01, 0.7, 1.7), new(2.74, 0.4, 1.2), new(3.76, 0.3, 0.8), new(5.4, 0.15, 0.4)];

    private static readonly Dictionary<string, Lazy<float[]>> All = new()
    {
        ["break-bell"] = new(() => Make(3.5, s => { for (var i = 0; i < 34; i++) Strike(s, i / 15.0, 1180, Metal); })),
        ["break-over"] = new(() => Make(4, s => { Strike(s, 0, 659.26, Tube); Strike(s, 0.65, 523.25, Tube); })),
        // The first line of the Westminster chimes, from 1793.
        ["day-end"] = new(() => Make(6, s => { double[] hz = [415.3, 369.99, 329.63, 246.94]; for (var i = 0; i < 4; i++) Strike(s, i * 0.75, hz[i], Tube); })),
        ["gong"] = new(() => Make(7, s => Strike(s, 0, 98, Plate))),
        ["alarm"] = new(() => Make(4, Siren)),
    };

    public static float[]? Find(string id) => All.TryGetValue(id, out var s) ? s.Value : null;
    public static IEnumerable<string> Names => All.Keys;

    private static float[] Make(double seconds, Action<double[]> draw)
    {
        var mono = new double[(int)(seconds * Audio.Rate)];
        draw(mono);
        var samples = new float[mono.Length * Audio.Channels];
        // The last 0.3 s fades, so a long tail never breaks off.
        for (var i = 0; i < mono.Length; i++) samples[i * 2] = samples[i * 2 + 1] = (float)(mono[i] * Math.Min(1, (mono.Length - i) / (0.3 * Audio.Rate)));
        Shot.Level(samples);
        return samples;
    }

    private static void Strike(double[] sound, double at, double hz, Partial[] partials)
    {
        var start = (int)(at * Audio.Rate);
        foreach (var p in partials)
            for (var i = start; i < sound.Length; i++)
            {
                var t = (i - start) / (double)Audio.Rate;
                sound[i] += p.Level * Math.Exp(-t / p.Decay) * Math.Min(1, t / 0.002) * Math.Sin(2 * Math.PI * hz * p.Ratio * t);
            }
    }

    private static void Siren(double[] sound)
    {
        double phase = 0;
        for (var i = 0; i < sound.Length; i++)
        {
            phase += 2 * Math.PI * (i / (Audio.Rate / 4) % 2 == 0 ? 960 : 770) / Audio.Rate;
            sound[i] = Math.Tanh(2.5 * Math.Sin(phase));
        }
    }
}
