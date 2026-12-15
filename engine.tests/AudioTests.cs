using System.Diagnostics;
using BingBong.Engine;

public class AudioTests
{
    private static float[] Sine(double hz, float amplitude, int frames)
    {
        var s = new float[Audio.Frame * frames];
        for (var i = 0; i < s.Length; i += 2) s[i] = s[i + 1] = amplitude * (float)Math.Sin(2 * Math.PI * hz * (i / 2) / Audio.Rate);
        return s;
    }

    private static readonly float[] Flat = new float[Equaliser.Bands];
    private static Mixer Playing(Ring ring, bool live, int prebuffer, bool paused = false)
    {
        var mixer = new Mixer { Mix = new(paused, 1, Flat) };
        mixer.Play(new Deck(ring, live, prebuffer));
        return mixer;
    }

    private static double Rms(ReadOnlySpan<float> s)
    {
        double sum = 0;
        foreach (var v in s) sum += v * v;
        return Math.Sqrt(sum / s.Length);
    }

    private static float[] Render(Mixer mixer, int frames)
    {
        var all = new float[Audio.Frame * frames];
        for (var i = 0; i < frames; i++) mixer.Render(all.AsSpan(i * Audio.Frame, Audio.Frame));
        return all;
    }

    private static float Step(ReadOnlySpan<float> s)
    {
        float max = 0;
        for (var i = 2; i < s.Length; i++) max = Math.Max(max, Math.Abs(s[i] - s[i - 2]));
        return max;
    }

    [Fact]
    public void Ring_keeps_order_across_the_wrap_and_never_splits()
    {
        var ring = new Ring(16);
        var next = 0f;
        var expected = 0f;
        var block = new float[6];
        for (var round = 0; round < 1000; round++)
        {
            for (var i = 0; i < 6; i++) block[i] = next + i;
            if (ring.Write(block)) next += 6;
            if (round % 3 == 0) continue;
            if (!ring.Read(block)) continue;
            foreach (var v in block) Assert.Equal(expected++, v);
        }
        Assert.True(expected > 3000);
        ring.Clear();
        Assert.False(ring.Read(new float[2]));
    }

    [Fact]
    public async Task Ring_survives_two_threads()
    {
        var ring = new Ring(4096);
        const int total = 2_000_000;
        var writer = Task.Run(() =>
        {
            var b = new float[96];
            for (var n = 0; n < total; n += 96)
            {
                for (var i = 0; i < 96; i++) b[i] = (n + i) % 100_003;
                while (!ring.Write(b)) Thread.Yield();
            }
        });
        var r = new float[160];
        for (var n = 0; n + 160 <= total; n += 160)
        {
            while (!ring.Read(r)) Thread.Yield();
            for (var i = 0; i < 160; i++) if (r[i] != (n + i) % 100_003) Assert.Fail($"sample {n + i} is wrong");
        }
        ring.Clear();
        await writer.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(1.0f)]
    [InlineData(4.0f)]
    [InlineData(40.0f)]
    public void Limiter_never_passes_the_ceiling(float amplitude)
    {
        var random = new Random(1);
        var s = Sine(70, amplitude, 100);
        for (var i = 0; i < s.Length; i++) if (random.Next(500) == 0) s[i] = (random.NextSingle() - 0.5f) * 3 * amplitude;
        var limiter = new Limiter();
        for (var i = 0; i < s.Length; i += Audio.Frame) limiter.Process(s.AsSpan(i, Audio.Frame));
        Assert.True(s.Max(Math.Abs) <= Limiter.Ceiling + 1e-4f, $"peak {s.Max(Math.Abs)}");
        Assert.True(s.Max(Math.Abs) > 0.5f, "the limiter killed the sound");
    }

    [Fact]
    public void Limiter_leaves_quiet_sound_alone_and_survives_nan()
    {
        var s = Sine(1000, 0.5f, 10);
        var original = (float[])s.Clone();
        var limiter = new Limiter();
        for (var i = 0; i < s.Length; i += Audio.Frame) limiter.Process(s.AsSpan(i, Audio.Frame));
        const int delay = (Audio.Rate * 5 / 1000 - 1) * 2;
        for (var i = delay; i < s.Length; i++) Assert.Equal(original[i - delay], s[i], 5);

        s[7] = float.NaN;
        s[8] = float.PositiveInfinity;
        for (var i = 0; i < s.Length; i += Audio.Frame) limiter.Process(s.AsSpan(i, Audio.Frame));
        Assert.All(s, v => Assert.True(float.IsFinite(v)));
    }

    [Fact]
    public void Pause_ramps_without_a_click_and_a_file_waits()
    {
        var ring = new Ring(Audio.Frame * 64);
        ring.Write(Sine(200, 0.8f, 60));
        var mixer = Playing(ring, live: false, Audio.Frame);
        var playing = Render(mixer, 10);
        var natural = Step(playing);
        mixer.Mix = new(true, 1, Flat);
        var fading = Render(mixer, 4);
        Assert.True(Step(fading) <= natural * 1.1f, $"click: {Step(fading)} against {natural}");
        Assert.Equal(0, Render(mixer, 5).Max(Math.Abs));
        var left = ring.Count;
        Render(mixer, 10);
        Assert.Equal(left, ring.Count);
        mixer.Mix = new(false, 1, Flat);
        Assert.True(Step(Render(mixer, 4)) <= natural * 1.1f);
        Assert.Equal(0.8f, Render(mixer, 3).Max(Math.Abs), 2);
    }

    [Fact]
    public void Live_source_keeps_running_while_paused()
    {
        var ring = new Ring(Audio.Frame * 64);
        ring.Write(Sine(200, 0.8f, 60));
        var mixer = Playing(ring, live: true, Audio.Frame, paused: true);
        Assert.Equal(0, Render(mixer, 20).Max(Math.Abs));
        Assert.Equal(Audio.Frame * 40, ring.Count);
    }

    [Fact]
    public void Dead_source_fades_to_silence_and_comes_back()
    {
        var ring = new Ring(Audio.Frame * 64);
        ring.Write(Sine(200, 0.8f, 10));
        var mixer = new Mixer { Mix = new(false, 1, Flat) };
        var deck = new Deck(ring, true, Audio.Frame * 5);
        mixer.Play(deck);
        var all = Render(mixer, 20);
        Assert.Equal(0.8f, all.AsSpan(Audio.Frame * 4, Audio.Frame * 3).ToArray().Max(Math.Abs), 2);
        Assert.True(Step(all) < 0.04f, $"click: {Step(all)}");
        Assert.Equal(0, all.AsSpan(Audio.Frame * 12).ToArray().Max(Math.Abs));
        Assert.Equal(1, deck.Underruns);
        ring.Write(Sine(200, 0.8f, 4));
        Assert.Equal(0, Render(mixer, 2).Max(Math.Abs));
        ring.Write(Sine(200, 0.8f, 10));
        Assert.True(Render(mixer, 5).Max(Math.Abs) > 0.7f);
    }

    [Fact]
    public async Task Loop_keeps_time_and_does_not_allocate()
    {
        var input = new Ring(Audio.Frame * 512);
        input.Write(Sine(440, 0.5f, 500));
        var output = new Ring(Audio.Frame * 512);
        var mixer = Playing(input, live: false, Audio.Frame);
        var loop = new AudioLoop(mixer, output);
        var clock = Stopwatch.StartNew();
        await loop.StartAsync(default);
        // Keep every control moving, because a change must not allocate either.
        for (var i = 0; i < 80; i++)
        {
            mixer.Mix = new(i % 20 == 0, i / 80f, [.. Flat.Select((_, b) => (float)((i + b) % 12))]);
            await Task.Delay(50);
        }
        var expected = clock.Elapsed.TotalSeconds * Audio.FramesPerSecond;
        Assert.InRange(loop.Frames, expected - 3, expected + 3);
        Assert.True(loop.Alive);
        await loop.StopAsync(default);
        Assert.Equal(0, loop.Allocated);
        Assert.Equal(0, loop.Skipped);
        Assert.Equal(loop.Frames * Audio.Frame, output.Count);
    }

    [Theory]
    [InlineData(0, 31)]
    [InlineData(3, 250)]
    [InlineData(5, 1000)]
    [InlineData(9, 16000)]
    public void Equaliser_lifts_its_own_band_and_leaves_the_rest(int band, double hz)
    {
        double Change(double at, float gain)
        {
            var s = Sine(at, 0.1f, 60);
            var gains = new float[Equaliser.Bands];
            gains[band] = gain;
            var eq = new Equaliser();
            for (var i = 0; i < s.Length; i += Audio.Frame) eq.Process(s.AsSpan(i, Audio.Frame), gains);
            var from = Audio.Frame * 10;
            return 20 * Math.Log10(Rms(s.AsSpan(from)) / Rms(Sine(at, 0.1f, 60).AsSpan(from)));
        }
        Assert.Equal(12, Change(hz, 12), 0.15);
        Assert.Equal(-12, Change(hz, -12), 0.15);
        Assert.Equal(0, Change(hz, 0), 0.001);
        Assert.InRange(Change(hz > 500 ? hz / 16 : hz * 16, 12), -0.2, 0.2);
    }

    [Fact]
    public void Moving_every_fader_does_not_click()
    {
        var ring = new Ring(Audio.Frame * 128);
        ring.Write(Sine(100, 0.1f, 100));
        var mixer = Playing(ring, live: true, Audio.Frame);
        Render(mixer, 10);
        mixer.Mix = new(false, 1, [.. Flat.Select(_ => 12f)]);
        var change = Render(mixer, 4);
        var after = Render(mixer, 20);
        // A click is a step larger than the loud sound itself makes.
        Assert.True(Step(change) <= Step(after) * 1.1f, $"click: {Step(change)} against {Step(after)}");
        Assert.True(after.Max(Math.Abs) <= Limiter.Ceiling + 1e-4f);
    }

    [Fact]
    public void Volume_works_without_a_click_and_zero_is_silent()
    {
        var ring = new Ring(Audio.Frame * 64);
        ring.Write(Sine(200, 0.5f, 60));
        var mixer = Playing(ring, live: true, Audio.Frame);
        var natural = Step(Render(mixer, 10));
        mixer.Mix = new(false, 0.5f, Flat);
        Assert.True(Step(Render(mixer, 3)) <= natural * 1.1f);
        Assert.Equal(0.125f, Render(mixer, 3).Max(Math.Abs), 2);
        mixer.Mix = new(false, 0, Flat);
        Render(mixer, 3);
        Assert.Equal(0, Render(mixer, 3).Max(Math.Abs));
        Assert.True(mixer.Levels.Peak > 0.4f, "the meters show the sound before the volume knob");
    }

    [Fact]
    public void Changing_station_keeps_the_old_one_until_the_new_one_has_sound()
    {
        Ring old = new(Audio.Frame * 512), fresh = new(Audio.Frame * 512);
        old.Write(Sine(200, 0.4f, 400));
        var mixer = new Mixer { Mix = new(false, 1, Flat) };
        Deck first = new(old, true, Audio.Frame), second = new(fresh, true, Audio.Frame * 5);
        mixer.Play(first);
        var natural = Step(Render(mixer, 20));
        mixer.Play(second);
        Assert.Equal(0.4f, Render(mixer, 50).AsSpan(Audio.Frame * 40).ToArray().Max(Math.Abs), 2);
        Assert.True(first.InUse);
        fresh.Write(Sine(200, 0.4f, 200));
        Assert.True(Step(Render(mixer, 20)) <= natural * 2.1f);
        Assert.False(first.InUse);
        Assert.Equal(0.4f, Render(mixer, 5).Max(Math.Abs), 2);
    }

    [Fact]
    public void A_dead_station_does_not_keep_the_old_one_and_silence_is_at_once()
    {
        var old = new Ring(Audio.Frame * 512);
        old.Write(Sine(200, 0.4f, 500));
        var mixer = new Mixer { Mix = new(false, 1, Flat) };
        Deck first = new(old, true, Audio.Frame), dead = new(new Ring(Audio.Frame * 8), true, Audio.Frame);
        mixer.Play(first);
        Render(mixer, 20);
        mixer.Play(dead);
        Render(mixer, 3 * Audio.FramesPerSecond + 20);
        Assert.Equal(0, Render(mixer, 5).Max(Math.Abs));
        Assert.False(first.InUse);

        var again = new Deck(old, true, Audio.Frame);
        mixer.Play(again);
        Assert.True(Render(mixer, 10).Max(Math.Abs) > 0.3f);
        Assert.False(dead.InUse);
        mixer.Play(null);
        Render(mixer, 15);
        Assert.Equal(0, Render(mixer, 5).Max(Math.Abs));
        Assert.False(again.InUse);
    }

    [Fact]
    public void Nervous_tuning_never_leaks_a_deck_or_goes_silent_for_good()
    {
        var mixer = new Mixer { Mix = new(false, 1, Flat) };
        var decks = new List<Deck>();
        for (var i = 0; i < 40; i++)
        {
            var ring = new Ring(Audio.Frame * 128);
            if (i % 3 != 0) ring.Write(Sine(200, 0.4f, 100));
            decks.Add(new Deck(ring, true, Audio.Frame));
            mixer.Play(decks[^1]);
            Render(mixer, i % 4);
        }
        var last = new Ring(Audio.Frame * 256);
        last.Write(Sine(200, 0.4f, 200));
        mixer.Play(new Deck(last, true, Audio.Frame));
        Render(mixer, 60);
        Assert.Equal(0.4f, Render(mixer, 5).Max(Math.Abs), 2);
        Assert.All(decks, d => Assert.False(d.InUse));
    }
}
