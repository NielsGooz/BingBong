using System.Diagnostics;
using System.Runtime.InteropServices;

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
            Interlocked.Increment(ref _restarts);
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(30)) delay = 0.5;
            log.LogWarning("{Name} stopped, next try in {Delay} s", name, delay);
            stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(delay));
            delay = Math.Min(delay * 2, 10);
        }
    }

    private void RunOnce(CancellationToken stop)
    {
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in (string[])["-hide_banner", "-loglevel", "warning", .. Arguments]) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) log.LogInformation("{Name}: {Line}", name, e.Data);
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

    private static void Kill(Process process)
    {
        try
        {
            process.Kill();
        }
        catch (InvalidOperationException) { /* Already gone. */ }
    }
}

/// <summary>Decodes a file (in a loop) or a radio stream into the ring buffer.</summary>
public sealed class Decoder(string id, string source, Ring ring, ILogger log) : Ffmpeg($"decoder {id}", log)
{
    public static bool IsLive(string source) => source.StartsWith("http", StringComparison.OrdinalIgnoreCase);

    /// <summary>The whitelist keeps a playlist from opening files on this machine.</summary>
    public static readonly string[] NetworkOptions = ["-protocol_whitelist", "http,https,tcp,tls,crypto", "-rw_timeout", "8000000", "-analyzeduration", "1000000"];

    protected override IEnumerable<string> Arguments =>
    [
        "-nostdin",
        .. IsLive(source) ? NetworkOptions : ["-stream_loop", "-1"],
        "-i", source, "-vn", "-f", "f32le", "-ar", $"{Audio.Rate}", "-ac", $"{Audio.Channels}", "pipe:1",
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
