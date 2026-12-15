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
        var mixer = new Mixer(ring, live: false, Audio.Frame);
        var playing = Render(mixer, 10);
        var natural = Step(playing);
        mixer.Paused = true;
        var fading = Render(mixer, 4);
        Assert.True(Step(fading) <= natural * 1.1f, $"click: {Step(fading)} against {natural}");
        Assert.Equal(0, Render(mixer, 5).Max(Math.Abs));
        var left = ring.Count;
        Render(mixer, 10);
        Assert.Equal(left, ring.Count);
        mixer.Paused = false;
        Assert.True(Step(Render(mixer, 4)) <= natural * 1.1f);
        Assert.Equal(0.8f, Render(mixer, 3).Max(Math.Abs), 2);
    }

    [Fact]
    public void Live_source_keeps_running_while_paused()
    {
        var ring = new Ring(Audio.Frame * 64);
        ring.Write(Sine(200, 0.8f, 60));
        var mixer = new Mixer(ring, live: true, Audio.Frame) { Paused = true };
        Assert.Equal(0, Render(mixer, 20).Max(Math.Abs));
        Assert.Equal(Audio.Frame * 40, ring.Count);
    }

    [Fact]
    public void Dead_source_fades_to_silence_and_comes_back()
    {
        var ring = new Ring(Audio.Frame * 64);
        ring.Write(Sine(200, 0.8f, 10));
        var mixer = new Mixer(ring, live: true, Audio.Frame * 5);
        var all = Render(mixer, 20);
        Assert.Equal(0.8f, all.AsSpan(Audio.Frame * 4, Audio.Frame * 3).ToArray().Max(Math.Abs), 2);
        Assert.True(Step(all) < 0.04f, $"click: {Step(all)}");
        Assert.Equal(0, all.AsSpan(Audio.Frame * 12).ToArray().Max(Math.Abs));
        Assert.Equal(1, mixer.Underruns);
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
        var loop = new AudioLoop(new Mixer(input, live: false, Audio.Frame), output);
        var clock = Stopwatch.StartNew();
        await loop.StartAsync(default);
        await Task.Delay(4000);
        var expected = clock.Elapsed.TotalSeconds * Audio.FramesPerSecond;
        Assert.InRange(loop.Frames, expected - 3, expected + 3);
        Assert.True(loop.Alive);
        await loop.StopAsync(default);
        Assert.Equal(0, loop.Allocated);
        Assert.Equal(0, loop.Skipped);
        Assert.Equal(loop.Frames * Audio.Frame, output.Count);
    }
}
