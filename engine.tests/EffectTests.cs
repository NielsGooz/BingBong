using BingBong.Engine;

public class EffectTests
{
    private static readonly float[] Flat = new float[Equaliser.Bands];

    private static float[] Sine(double hz, float amplitude, double seconds)
    {
        var s = new float[(int)(seconds * Audio.Rate) * 2];
        for (var i = 0; i < s.Length; i += 2) s[i] = s[i + 1] = amplitude * (float)Math.Sin(2 * Math.PI * hz * (i / 2) / Audio.Rate);
        return s;
    }

    private static float[] Render(Mixer mixer, double seconds)
    {
        var all = new float[Audio.Frame * (int)Math.Round(seconds * Audio.FramesPerSecond)];
        for (var i = 0; i < all.Length; i += Audio.Frame) mixer.Render(all.AsSpan(i, Audio.Frame));
        return all;
    }

    /// <summary>Strength of one tone, from a whole number of periods at both frequencies used here.</summary>
    private static double Tone(float[] s, double hz)
    {
        double re = 0, im = 0;
        for (var i = 0; i < s.Length; i += 2)
        {
            re += s[i] * Math.Cos(2 * Math.PI * hz * (i / 2) / Audio.Rate);
            im += s[i] * Math.Sin(2 * Math.PI * hz * (i / 2) / Audio.Rate);
        }
        return 2 * Math.Sqrt(re * re + im * im) / (s.Length / 2);
    }

    private static float Step(ReadOnlySpan<float> s)
    {
        float max = 0;
        for (var i = 2; i < s.Length; i++) max = Math.Max(max, Math.Abs(s[i] - s[i - 2]));
        return max;
    }

    [Fact]
    public void An_effect_ducks_the_music_and_the_music_comes_back()
    {
        var ring = new Ring(Audio.Rate * Audio.Channels * 4);
        ring.Write(Sine(200, 0.4f, 4));
        var mixer = new Mixer { Mix = new(false, 1, Flat) };
        mixer.Play(new Deck(ring, live: false, Audio.Frame));
        Assert.Equal(0.4, Tone(Render(mixer, 0.5)[(Audio.Frame * 5)..], 200), 2);

        Assert.True(mixer.Ring(new Shot("first", Sine(1000, 0.5f, 1))));
        Assert.False(mixer.Ring(new Shot("second", Sine(1000, 0.5f, 1))));
        Assert.Equal("first", mixer.Shot?.Id);
        var start = Render(mixer, 0.2);
        var during = Render(mixer, 0.5);
        Assert.Equal(0.5, Tone(during, 1000), 2);
        Assert.Equal(0.08, Tone(during, 200), 2); // -14 dB
        // The steepest step of both tones together, and nothing above it.
        Assert.True(Step(start) < 0.5 * 2 * Math.PI * 1000 / Audio.Rate + 0.4 * 2 * Math.PI * 200 / Audio.Rate + 0.005, $"click: {Step(start)}");

        Render(mixer, 1.2);
        Assert.Null(mixer.Shot);
        var after = Render(mixer, 0.5);
        Assert.Equal(0.4, Tone(after, 200), 2);
        Assert.Equal(0, Tone(after, 1000), 3);
    }

    [Fact]
    public void An_effect_sounds_while_paused_and_stops_without_a_click()
    {
        var mixer = new Mixer { Mix = new(true, 1, Flat) };
        Render(mixer, 0.1);
        var shot = new Shot("x", Sine(1000, 0.5f, 5));
        mixer.Ring(shot);
        Assert.Equal(0.5, Tone(Render(mixer, 0.5)[(Audio.Frame * 5)..], 1000), 2);
        shot.Stop();
        Assert.True(Step(Render(mixer, 0.06)) < 0.5 * 2 * Math.PI * 1000 / Audio.Rate * 1.05);
        Assert.Equal(0, Render(mixer, 0.1).Max(Math.Abs));
        Assert.Null(mixer.Shot);
    }

    [Fact]
    public void Built_in_effects_are_equally_loud_short_and_end_in_silence()
    {
        Assert.Equal(["break-bell", "break-over", "day-end", "gong", "alarm"], Chimes.Names);
        foreach (var name in Chimes.Names)
        {
            Assert.True(Library.IsId(name));
            var s = Chimes.Find(name)!;
            Assert.InRange(s.Length / 2.0 / Audio.Rate, 2, 8);
            Assert.InRange(s.Max(Math.Abs), 0.6f, 0.7001f);
            Assert.Equal(0, s[0]);
            Assert.InRange(s.AsSpan(s.Length - 20).ToArray().Max(Math.Abs), 0, 0.002f);
        }
        Assert.Null(Chimes.Find("nothing"));
    }

    [Fact]
    public void A_file_is_levelled_and_silence_is_refused()
    {
        var quiet = Sine(300, 0.05f, 0.5);
        quiet[1000] = float.NaN;
        Assert.True(Shot.Level(quiet));
        Assert.Equal(0.7f, quiet.Max(Math.Abs), 2);
        Assert.Equal(0, quiet[^1]);
        Assert.False(Shot.Level(new float[1000]));
        Assert.False(Shot.Level([]));
    }

    [Theory]
    [InlineData("../engine.json"), InlineData("/etc/passwd"), InlineData("a/b"), InlineData(""), InlineData(null), InlineData("a.b"), InlineData("a\n")]
    public void Only_plain_names_reach_the_library(string? id) => Assert.False(Library.IsId(id));
}

public class ReelTests
{
    private static Item[] Songs(string names) => [.. names.Select(c => new Item($"{c}", 0))];
    private static string Play(Reel reel, int count) => string.Concat(Enumerable.Range(0, count).Select(_ => reel.Next()!.Id));

    [Fact]
    public void Plays_in_order_and_starts_over()
    {
        Assert.Equal("abcabca", Play(new Reel(Songs("abc"), false), 7));
        Assert.Equal("aaa", Play(new Reel(Songs("a"), true), 3));
        Assert.Null(new Reel([], true).Next());
    }

    [Fact]
    public void Shuffle_plays_every_song_once_a_round_and_never_one_twice_in_a_row()
    {
        for (var n = 0; n < 200; n++)
        {
            var heard = Play(new Reel(Songs("abcd"), true), 12);
            for (var i = 0; i < 12; i += 4) Assert.Equal("abcd", string.Concat(heard.Substring(i, 4).Order()));
            for (var i = 1; i < 12; i++) Assert.NotEqual(heard[i - 1], heard[i]);
        }
    }

    [Fact]
    public void A_changed_list_goes_on_after_the_song_that_plays()
    {
        var reel = new Reel(Songs("abc"), false);
        Play(reel, 2);
        reel.Set(Songs("xabyc"), false);
        Assert.Equal("ycxab", Play(reel, 5));
        reel.Set(Songs("pq"), false); // The song that plays is gone.
        Assert.Equal("pqp", Play(reel, 3));
        reel.Set(Songs("pqrs"), true);
        Assert.Equal("pqrs", string.Concat(Play(reel, 4).Order()));
    }

    [Fact]
    public void Skipping_never_jumps_over_a_song_that_was_only_prepared()
    {
        var reel = new Reel(Songs("abc"), false);
        Play(reel, 1);
        Assert.Equal("bca", Play(new Reel(reel, "a"), 3));
        Play(reel, 1); // The decoder already has b in hand, but a is still heard.
        Assert.Equal("bca", Play(new Reel(reel, "a"), 3));
        Play(reel, 2); // Also at the start of the next round.
        Assert.Equal("abc", Play(new Reel(reel, "c"), 3));
        Assert.Equal("bca", Play(new Reel(reel, "a"), 3));
    }
}
