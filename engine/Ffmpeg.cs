using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace BingBong.Engine;

/// <summary>Keeps one ffmpeg process alive. Restarts it with backoff, and kills it when it stops making progress.</summary>
public abstract class Ffmpeg(string name, ILogger log) : BackgroundService
{
    private static readonly TimeSpan Stall = TimeSpan.FromSeconds(8);
    private long _progressAt;
    private volatile bool _running;
    private int _restarts;

    public bool Running => _running;
    public int Restarts => Volatile.Read(ref _restarts);

    protected abstract IEnumerable<string> Arguments { get; }
    protected virtual string LogLevel => "warning";
    /// <summary>One line that ffmpeg wrote about itself.</summary>
    protected virtual void Said(string line) => log.LogInformation("{Name}: {Line}", name, line);
    protected virtual void Starting() { }
    /// <summary>The process did its work and the next one can start at once.</summary>
    protected virtual bool Finished => false;
    /// <summary>Moves audio until the process ends. Blocking, on its own thread.</summary>
    protected abstract void Pump(Process process, CancellationToken stop);
    protected void Progress() => Volatile.Write(ref _progressAt, Stopwatch.GetTimestamp());

    protected override Task ExecuteAsync(CancellationToken stop) =>
        Task.Factory.StartNew(() => Supervise(stop), stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void Supervise(CancellationToken stop)
    {
        var delay = 0.5;
        while (!stop.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                RunOnce(stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                log.LogWarning("{Name} failed: {Message}", name, e.Message);
            }
            catch (Exception) { /* Shutting down: a broken pipe is expected here. */ }
            _running = false;
            if (stop.IsCancellationRequested) return;
            if (Finished)
            {
                delay = 0.5;
                continue;
            }
            Interlocked.Increment(ref _restarts);
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(30)) delay = 0.5;
            log.LogWarning("{Name} stopped, next try in {Delay} s", name, delay);
            stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(delay));
            delay = Math.Min(delay * 2, 10);
        }
    }

    private void RunOnce(CancellationToken stop)
    {
        Starting();
        var info = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.Latin1, // Keeps every byte, see Readable.
        };
        foreach (var a in (string[])["-hide_banner", "-nostats", "-loglevel", LogLevel, .. Arguments]) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Said(Readable(e.Data));
        };
        process.BeginErrorReadLine();
        Progress();
        _running = true;
        log.LogInformation("{Name} started", name);
        using var watchdog = new Timer(_ =>
        {
            if (Stopwatch.GetElapsedTime(Volatile.Read(ref _progressAt)) < Stall) return;
            log.LogWarning("{Name} made no progress for {Seconds} s", name, Stall.TotalSeconds);
            Kill(process);
        }, null, 1000, 1000);
        using var cancel = stop.Register(() => Kill(process));
        try
        {
            Pump(process, stop);
        }
        finally
        {
            Kill(process);
            process.WaitForExit(2000);
        }
    }

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);
    /// <summary>Stations send track text as UTF-8 or as Latin-1, without saying which.</summary>
    public static string Readable(string latin1)
    {
        try
        {
            return Strict.GetString(Encoding.Latin1.GetBytes(latin1));
        }
        catch (DecoderFallbackException)
        {
            return latin1;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill();
        }
        catch (InvalidOperationException) { /* Already gone. */ }
    }
}

/// <summary>Decodes a radio stream, or the songs of a playlist one after the other, into the ring buffer.</summary>
public sealed partial class Decoder(Source source, Reel? reel, Library library, Ring ring, ILogger log) : Ffmpeg($"decoder {source.Id}", log)
{
    private Item? _item;
    private bool _gotSound;
    private readonly Queue<(long At, string Text)> _coming = [];
    private string _title = "";

    /// <summary>The track text that belongs to the sound of this moment, as the station sent it, or the id of the song. Empty when there is none.</summary>
    public string Title
    {
        get
        {
            lock (_coming)
            {
                while (_coming.TryPeek(out var next) && next.At <= ring.Consumed) _title = _coming.Dequeue().Text;
                return _title;
            }
        }
    }

    // The text runs ahead of the sound by what is still in the buffer, so it waits for its place.
    private void Expect(string text)
    {
        lock (_coming)
        {
            if (_coming.Count < 100) _coming.Enqueue((ring.Written, text));
        }
    }

    // ffmpeg reports track text at level verbose only.
    protected override string LogLevel => "level+repeat+verbose";
    protected override void Starting()
    {
        _gotSound = false;
        _item = reel?.Next();
        Expect(_item?.Id ?? "");
    }
    // A song that gave no sound counts as trouble: the next one starts after a pause, so a broken list cannot run wild.
    protected override bool Finished => reel is not null && _gotSound;
    protected override void Said(string line)
    {
        if (reel is null && Update().Match(line) is { Success: true } m)
        {
            if (m.Groups[1].Value == "StreamTitle") Expect(m.Groups[2].Value.Trim() is { Length: > 300 } long_ ? long_[..300] : m.Groups[2].Value.Trim());
            // Some stations mark an advert that way, with the name of the advert as title.
            else if (m.Groups[1].Value == "adw_ad" && m.Groups[2].Value == "true") Expect("");
        }
        else if (Trouble().IsMatch(line)) base.Said(line);
    }

    [GeneratedRegex(@"\[verbose\] Metadata update for (\w+): (.*)$")]
    private static partial Regex Update();
    [GeneratedRegex(@"\[(warning|error|fatal|panic)\]")]
    private static partial Regex Trouble();

    public static bool IsLive(string source) => source.StartsWith("http", StringComparison.OrdinalIgnoreCase);

    /// <summary>The whitelist keeps a playlist from opening files on this machine.</summary>
    public static readonly string[] NetworkOptions = ["-protocol_whitelist", "http,https,tcp,tls,crypto", "-rw_timeout", "8000000", "-analyzeduration", "1000000"];

    protected override IEnumerable<string> Arguments =>
    [
        "-nostdin",
        .. _item is { } song
            ? [.. library.Open(song.Id), "-map", "0:a:0", "-af", string.Create(CultureInfo.InvariantCulture, $"volume={song.Gain:0.0}dB")]
            : (string[])[.. NetworkOptions, "-i", source.Url!],
        "-vn", "-f", "f32le", "-ar", $"{Audio.Rate}", "-ac", $"{Audio.Channels}", "pipe:1",
    ];

    protected override void Pump(Process process, CancellationToken stop)
    {
        var bytes = new byte[Audio.Frame * sizeof(float)];
        var stream = process.StandardOutput.BaseStream;
        while (stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) == bytes.Length)
        {
            // A full buffer is the normal state for a file: the audio clock sets the pace.
            while (!ring.Write(MemoryMarshal.Cast<byte, float>(bytes)))
            {
                if (stop.IsCancellationRequested) return;
                Progress();
                Thread.Sleep(5);
            }
            _gotSound = true;
            Progress();
        }
    }
}

/// <summary>Encodes the mix to Opus and publishes it to MediaMTX over RTSP.</summary>
public sealed class Encoder(string target, Ring ring, ILogger<Encoder> log) : Ffmpeg("encoder", log)
{
    protected override IEnumerable<string> Arguments =>
    [
        "-fflags", "nobuffer", "-probesize", "32", "-analyzeduration", "0",
        "-f", "f32le", "-ar", $"{Audio.Rate}", "-ac", $"{Audio.Channels}", "-i", "pipe:0",
        "-c:a", "libopus", "-b:a", "160k", "-application", "audio", "-frame_duration", "20",
        "-flush_packets", "1", "-f", "rtsp", "-rtsp_transport", "tcp", target,
    ];

    protected override void Pump(Process process, CancellationToken stop)
    {
        var frame = new float[Audio.Frame];
        var stream = process.StandardInput.BaseStream;
        ring.Clear(); // Old sound from before a restart is delay, not music.
        while (!stop.IsCancellationRequested)
        {
            if (!ring.Read(frame))
            {
                if (process.HasExited) return;
                Thread.Sleep(2);
                continue;
            }
            stream.Write(MemoryMarshal.AsBytes<float>(frame));
            stream.Flush();
            Progress();
        }
    }
}
