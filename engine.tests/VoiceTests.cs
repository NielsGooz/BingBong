using System.Runtime.InteropServices;
using BingBong.Engine;

public class VoiceTests
{
    private static readonly float[] Flat = new float[Equaliser.Bands];
    private const int Chime = (int)(Voice.ChimeSeconds * Audio.Rate);

    public static float[] Tone(double hz, double amplitude, double seconds, int rate = Audio.Rate) =>
        [.. Enumerable.Range(0, (int)(seconds * rate)).Select(i => (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate)))];

    /// <summary>Sounds like a voice to a compressor: a buzz with overtones, four syllables a second.</summary>
    private static float[] Speech(double amplitude, double seconds) =>
        [.. Enumerable.Range(0, (int)(seconds * Audio.Rate)).Select(i =>
        {
            var t = i / (double)Audio.Rate;
            double v = 0;
            for (var h = 1; h <= 30; h++) v += Math.Sin(2 * Math.PI * 130 * h * t + h * h) / h;
            return (float)(amplitude * 0.5 * v * Math.Max(0, Math.Sin(2 * Math.PI * 4 * t)));
        })];

    /// <summary>Opens the channel and puts a whole message in, as the request does.</summary>
    public static Voice Say(Mixer mixer, float roughness, float[] mono, int rate = Audio.Rate)
    {
        var voice = new Voice("Test", roughness);
        Assert.True(mixer.Open(voice));
        short[] pcm = [.. mono.Select(s => (short)(s * 32767))];
        voice.Listen(new MemoryStream(MemoryMarshal.AsBytes<short>(pcm).ToArray()), rate, default).GetAwaiter().GetResult();
        voice.End();
        return voice;
    }

    private static Mixer Silent() => new() { Mix = new(true, 1, Flat) };

    /// <summary>The left channel.</summary>
    private static float[] Render(Mixer mixer, double seconds)
    {
        var all = new float[Audio.Frame * (int)Math.Round(seconds * Audio.FramesPerSecond)];
        for (var i = 0; i < all.Length; i += Audio.Frame) mixer.Render(all.AsSpan(i, Audio.Frame));
        Assert.All(all, s => Assert.True(Math.Abs(s) <= Limiter.Ceiling));
        return [.. all.Where((_, i) => i % 2 == 0)];
    }

    private static double Rms(ReadOnlySpan<float> s)
    {
        double sum = 0;
        foreach (var x in s) sum += x * x;
        return Math.Sqrt(sum / s.Length);
    }
    private static double Db(double a, double b) => 20 * Math.Log10(a / b);

    private static double Strength(ReadOnlySpan<float> s, double hz)
    {
        double re = 0, im = 0;
        for (var i = 0; i < s.Length; i++)
        {
            re += s[i] * Math.Cos(2 * Math.PI * hz * i / Audio.Rate);
            im += s[i] * Math.Sin(2 * Math.PI * hz * i / Audio.Rate);
        }
        return 2 * Math.Sqrt(re * re + im * im) / s.Length;
    }

    [Theory]
    [InlineData(48000), InlineData(44100), InlineData(16000)]
    public void The_chime_comes_first_and_no_word_is_lost(int rate)
    {
        var mixer = Silent();
        // Speaks at once, so all of it falls inside the chime.
        Say(mixer, 0, Tone(1000, 0.3, 1, rate), rate);
        Assert.Equal("Test", mixer.Voice?.Name);
        var heard = Render(mixer, 3);
        Assert.True(Strength(heard.AsSpan(4800, 19200), 659.26) > 0.05, "no bing");
        Assert.True(Strength(heard.AsSpan(31200, 19200), 523.25) > 0.05, "no bong");
        Assert.True(Strength(heard.AsSpan(0, Chime), 1000) < 0.01);
        // The voice keeps its pitch at every rate of the microphone, and lasts as long as it was spoken.
        Assert.True(Strength(heard.AsSpan(Chime + 4800, 38400), 1000) > 0.15);
        Assert.True(Rms(heard.AsSpan(Chime + 1200, 2400)) > 0.1, "the first word is cut off");
        Assert.True(Rms(heard.AsSpan(Chime + 45000, 2400)) > 0.1, "the last word is cut off");
        Assert.Null(mixer.Voice);
        Assert.Equal(0, heard.AsSpan(Chime + Audio.Rate + 14400).ToArray().Max(Math.Abs), 3);
    }

    [Fact]
    public void The_rougher_the_more_it_sounds_like_a_horn()
    {
        static double InBand(float roughness)
        {
            var mixer = Silent();
            Say(mixer, roughness, Speech(0.3, 2));
            var voice = Render(mixer, 3.2).AsSpan(Chime + 24000, 48000);
            double inside = 0, all = 0;
            for (var hz = 50; hz < 16000; hz += 10)
            {
                var p = Math.Pow(Strength(voice, hz), 2);
                all += p;
                if (hz is >= 400 and <= 4000) inside += p;
            }
            return inside / all;
        }
        var (lobby, school, station) = (InBand(0), InBand(0.5f), InBand(1));
        Assert.True(lobby < school - 0.1 && school < station - 0.1 && station > 0.93, $"{lobby:P0}, {school:P0}, {station:P0} between 400 and 4000 Hz");
    }

    [Fact]
    public void A_tap_on_the_phone_does_not_silence_a_soft_voice()
    {
        var speech = Speech(0.05, 2);
        for (var i = 2400; i < 2500; i++) speech[i] = 0.95f;
        var mixer = Silent();
        Say(mixer, 0.5f, speech);
        var heard = Db(Rms(Render(mixer, 3).AsSpan(Chime + 24000, 48000)), 1);
        Assert.True(heard > -20, $"the voice comes out at {heard:0.0} dB");
    }

    [Theory]
    [InlineData(0), InlineData(0.5f), InlineData(1)]
    public void Soft_and_loud_talkers_come_out_the_same_and_above_the_hiss(float roughness)
    {
        double Level(double amplitude)
        {
            var mixer = Silent();
            Say(mixer, roughness, Speech(amplitude, 2.5));
            return Rms(Render(mixer, 3.6).AsSpan(Chime + 48000, 48000));
        }
        var (soft, loud) = (Level(0.04), Level(0.8));
        Assert.True(Math.Abs(Db(soft, loud)) < 3, $"{Db(soft, loud):0.0} dB apart");
        // Radio is -12 LUFS and goes down 14 dB. A voice must stand well above that.
        Assert.InRange(Db(loud, 1), -20, -6);

        var quiet = Silent();
        Say(quiet, roughness, new float[Audio.Rate * 2]);
        var hiss = Rms(Render(quiet, 3.2).AsSpan(Chime + 48000, 24000));
        Assert.True(Db(loud, hiss) > 15, $"only {Db(loud, hiss):0.0} dB above hiss and hum");
    }

    [Theory]
    [InlineData(0), InlineData(0.5f), InlineData(1)]
    public async Task A_message_does_not_go_round_when_the_speaker_is_in_the_same_room(float roughness)
    {
        // The microphone also hears the speaker, at least 12 dB below the voice. From about 7 dB below it does go round.
        // After 2 s the talker is quiet but still holds the button.
        var mixer = Silent();
        var voice = new Voice("Test", roughness);
        mixer.Open(voice);
        var talk = Speech(0.3, 2);
        var frame = new float[Audio.Frame];
        var pcm = new Pipe();
        var listening = voice.Listen(pcm, Audio.Rate, default);
        var heard = new List<float>();
        for (var i = 0; i < 12 * Audio.FramesPerSecond; i++)
        {
            mixer.Render(frame);
            var block = new short[960];
            for (var k = 0; k < 960; k++)
            {
                heard.Add(frame[k * 2]);
                var at = i * 960 + k;
                block[k] = (short)(32767 * Math.Clamp((at < talk.Length ? talk[at] : 0) + frame[k * 2] * 0.05f, -1, 1));
            }
            pcm.Put(MemoryMarshal.AsBytes<short>(block).ToArray());
        }
        pcm.Put([]);
        await listening;
        var said = Rms(CollectionsMarshal.AsSpan(heard).Slice(Chime + 48000, 48000));
        var later = Rms(CollectionsMarshal.AsSpan(heard).Slice(Audio.Rate * 8, Audio.Rate * 3));
        Assert.True(Db(later, said) < -15, $"still {Db(later, said):0.0} dB after 8 s");
    }

    /// <summary>A body that comes in piece by piece. An empty piece ends it.</summary>
    private sealed class Pipe : MemoryStream
    {
        private readonly System.Collections.Concurrent.BlockingCollection<byte[]> _pieces = [];
        public void Put(byte[] piece)
        {
            _pieces.Add(piece);
            // The other side takes it before the next 20 ms start.
            while (piece.Length > 0 && _pieces.Count > 0) Thread.Yield();
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken stop = default) => new(Task.Run(() =>
        {
            var piece = _pieces.Take(stop);
            piece.CopyTo(buffer);
            return piece.Length;
        }, stop));
    }

    [Fact]
    public void One_talker_at_a_time_and_a_person_goes_before_a_sound_effect()
    {
        var mixer = Silent();
        Render(mixer, 0.1);
        Assert.True(mixer.Ring(new Shot("long", new float[Audio.Rate * 20])));
        Say(mixer, 0.5f, Tone(1000, 0.3, 0.2));
        Assert.False(mixer.Open(new Voice("Second", 0)));
        Assert.False(mixer.Ring(new Shot("late", new float[Audio.Rate])));
        Render(mixer, 0.1);
        Assert.Null(mixer.Shot);
        Render(mixer, 2);
        Assert.True(mixer.Open(new Voice("Second", 0)));
    }

    [Fact]
    public async Task A_finished_recording_is_played_whole_and_can_be_cut_short()
    {
        // Longer than the ring, and all of it at once.
        byte[] Recording() => MemoryMarshal.AsBytes<short>(Tone(1000, 0.3, 9, 24000).Select(s => (short)(s * 32767)).ToArray()).ToArray();
        var mixer = Silent();
        var voice = new Voice("Long", 0);
        mixer.Open(voice);
        var listening = voice.Listen(new MemoryStream(Recording()), 24000, default);
        var heard = 0;
        while (mixer.Voice is not null)
        {
            if (Strength(Render(mixer, 0.02), 1000) > 0.1) heard++;
            await Task.Delay(1);
            if (listening.IsCompleted) voice.End();
        }
        Assert.InRange(heard / (double)Audio.FramesPerSecond, 8.9, 9.1);

        voice = new Voice("Cut", 0);
        mixer.Open(voice);
        listening = voice.Listen(new MemoryStream(Recording()), 24000, default);
        Render(mixer, 2);
        voice.Cut();
        Render(mixer, 0.2);
        Assert.Null(mixer.Voice);
        await listening.WaitAsync(TimeSpan.FromSeconds(1)); // And nothing waits for a channel that is closed.
    }

    [Fact]
    public void A_connection_that_hangs_closes_by_itself()
    {
        var mixer = Silent();
        mixer.Open(new Voice("Gone", 0.5f));
        Render(mixer, 3);
        Assert.NotNull(mixer.Voice);
        Render(mixer, 0.8);
        Assert.Null(mixer.Voice);
    }

    /// <summary>For the ear: SPEECH=speech.wav (48 kHz, 16 bit, mono) writes intercom-0.wav, -50 and -100 beside it.</summary>
    [Fact]
    public async Task Render_for_the_ear()
    {
        if (Environment.GetEnvironmentVariable("SPEECH") is not { } file) return;
        var speech = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(file).AsSpan(44)).ToArray().Select(s => s / 32768f).ToArray();
        foreach (var level in new[] { 0, 50, 100 })
        {
            var mixer = Silent();
            var voice = new Voice("Ear", level / 100f);
            mixer.Open(voice);
            var pipe = new Pipe();
            var listening = voice.Listen(pipe, Audio.Rate, default);
            var heard = new List<float>();
            for (var at = 0; mixer.Voice is not null; at += 960)
            {
                if (at < speech.Length) pipe.Put(MemoryMarshal.AsBytes<short>(speech.Skip(at).Take(960).Select(s => (short)(s * 32767)).ToArray()).ToArray());
                else if (!listening.IsCompleted)
                {
                    pipe.Put([]);
                    await listening;
                    voice.End();
                }
                heard.AddRange(Render(mixer, 0.02));
            }
            using var wav = new BinaryWriter(File.Create(Path.Combine(Path.GetDirectoryName(file)!, $"intercom-{level}.wav")));
            wav.Write("RIFF"u8); wav.Write(36 + heard.Count * 2); wav.Write("WAVEfmt "u8); wav.Write(16); wav.Write((short)1); wav.Write((short)1);
            wav.Write(Audio.Rate); wav.Write(Audio.Rate * 2); wav.Write((short)2); wav.Write((short)16); wav.Write("data"u8); wav.Write(heard.Count * 2);
            foreach (var s in heard) wav.Write((short)(s * 32767));
        }
    }
}
