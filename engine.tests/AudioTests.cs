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
        // Drift correction takes one sample pair more or less.
        Assert.InRange(ring.Count, Audio.Frame * 40 - 4, Audio.Frame * 40 + 4);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Loop_keeps_time_and_does_not_allocate(bool live)
    {
        var input = new Ring(Audio.Frame * 512);
        input.Write(Sine(440, 0.5f, 500));
        var output = new Ring(Audio.Frame * 512);
        var mixer = Playing(input, live, Audio.Frame);
        var loop = new AudioLoop(mixer, output);
        var clock = Stopwatch.StartNew();
        await loop.StartAsync(default);
        // Keep every control moving, because a change must not allocate either.
        for (var i = 0; i < 80; i++)
        {
            mixer.Mix = new(i % 20 == 0, i / 80f, [.. Flat.Select((_, b) => (float)((i + b) % 12))]);
            if (i % 10 == 0) mixer.Ring(new Shot("x", Sine(300, 0.5f, 20)));
            if (i % 40 == 5) mixer.Shot?.Stop();
            if (i == 12) VoiceTests.Say(mixer, 0.5f, VoiceTests.Tone(900, 0.3, 0.5));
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
        var mixer = Playing(ring, live: false, Audio.Frame);
        Render(mixer, 10);
        mixer.Mix = new(false, 1, [.. Flat.Select(_ => 12f)]);
        var change = Render(mixer, 4);
        var after = Render(mixer, 20);
        // A click is a step larger than the loud sound itself makes.
        Assert.True(Step(change) <= Step(after) * 1.1f, $"click: {Step(change)} against {Step(after)}");
        Assert.True(after.Max(Math.Abs) <= Limiter.Ceiling + 1e-4f);
    }

    [Fact]
    public void Moving_every_fader_does_not_click_at_any_moment_of_the_wave()
    {
        for (var skip = 0; skip < 480; skip += 40)
        {
            var ring = new Ring(Audio.Frame * 128);
            ring.Write(Sine(100, 0.1f, 100));
            if (skip > 0) ring.Read(new float[skip * 2]);
            var mixer = Playing(ring, live: true, Audio.Frame);
            Render(mixer, 10);
            mixer.Mix = new(false, 1, [.. Flat.Select(_ => 12f)]);
            var s = Render(mixer, 4);
            // The bend of the wave. A jump shows up here at once, a tone that only gets louder does not.
            float bend = 0;
            for (var i = 4; i < s.Length; i++) bend = Math.Max(bend, Math.Abs(s[i] - 2 * s[i - 2] + s[i - 4]));
            Assert.True(bend < 0.002f, $"click: {bend} at {skip}");
        }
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

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(10000)]
    [InlineData(16000)]
    public void Playing_faster_or_slower_keeps_the_sound_clean(double hz)
    {
        foreach (var speed in (double[])[1 - Resampler.Limit, 1, 1.00005, 1 + Resampler.Limit])
        {
            const int frames = 150;
            var ring = new Ring(Audio.Frame * 200);
            ring.Write(Sine(hz, 0.5f, 160));
            var resampler = new Resampler();
            var s = new float[Audio.Frame * frames];
            for (var i = 0; i < frames; i++) Assert.True(resampler.Read(ring, s.AsSpan(i * Audio.Frame, Audio.Frame), speed));
            // Take the pure tone out, by least squares. What is left is noise and distortion.
            double ss = 0, cc = 0, sc = 0, sy = 0, cy = 0;
            var w = 2 * Math.PI * hz * speed / Audio.Rate;
            const int skip = 200;
            var n = s.Length / 2;
            for (var i = skip; i < n; i++)
            {
                double a = Math.Sin(w * i), b = Math.Cos(w * i);
                ss += a * a; cc += b * b; sc += a * b; sy += a * s[i * 2]; cy += b * s[i * 2];
            }
            var det = ss * cc - sc * sc;
            double p = (sy * cc - cy * sc) / det, q = (cy * ss - sy * sc) / det, rest = 0;
            for (var i = skip; i < n; i++) rest += Math.Pow(s[i * 2] - p * Math.Sin(w * i) - q * Math.Cos(w * i), 2);
            var level = Math.Sqrt(p * p + q * q);
            var noise = 20 * Math.Log10(Math.Sqrt(rest / (n - skip)) / (level / Math.Sqrt(2)));
            Assert.Equal(0, 20 * Math.Log10(level / 0.5), 0.1);
            Assert.True(noise < -80, $"{hz} Hz at {speed}: noise {noise:0.0} dB");
            Assert.InRange((ring.Written - ring.Consumed) / 2, 160 * 960 - frames * 960 * speed - 2, 160 * 960 - frames * 960 * speed + 2);
        }
    }

    [Theory]
    [InlineData(1000e-6, 1.0)]
    [InlineData(-1000e-6, 1.0)]
    [InlineData(0, 5.0)]
    public void A_station_with_another_clock_never_runs_the_buffer_empty_or_full(double drift, double burst)
    {
        var ring = new Ring(Audio.Rate * Audio.Channels * 8);
        var deck = new Deck(ring, true, Audio.Rate * Audio.Channels);
        ring.Write(new float[(int)(Audio.Rate * burst) * Audio.Channels]);
        float[] mix = new float[Audio.Frame], scratch = new float[Audio.Frame], chunk = new float[Audio.Frame * 60];
        double owed = 0, least = 99, most = 0;
        // 0.1 % is ten times worse than a normal clock. In two hours that is 7 s, far more than the buffer holds.
        const int frames = 2 * 3600 * Audio.FramesPerSecond;
        for (var i = 0; i < frames; i++)
        {
            // The network delivers in lumps of half a second.
            owed += Audio.Frame / Audio.Channels * (1 + drift);
            if (i % 25 == 24)
            {
                var pairs = (int)owed;
                owed -= pairs;
                Assert.True(ring.Write(chunk.AsSpan(0, pairs * Audio.Channels)));
            }
            deck.AddTo(mix, scratch, true, false);
            if (i < frames / 2) continue;
            least = Math.Min(least, deck.InHand);
            most = Math.Max(most, deck.InHand);
        }
        Assert.Equal(0, deck.Underruns);
        Assert.InRange(least, Deck.Target - 0.8, Deck.Target + 0.8);
        Assert.InRange(most, Deck.Target - 0.8, Deck.Target + 0.8);
    }

    [Fact]
    public void Track_text_is_read_in_both_encodings()
    {
        static string Sent(System.Text.Encoding e, string s) => System.Text.Encoding.Latin1.GetString(e.GetBytes(s));
        Assert.Equal("Beyoncé - Déjà Vu", Ffmpeg.Readable(Sent(System.Text.Encoding.UTF8, "Beyoncé - Déjà Vu")));
        Assert.Equal("Beyoncé - Déjà Vu", Ffmpeg.Readable(Sent(System.Text.Encoding.Latin1, "Beyoncé - Déjà Vu")));
    }
}
