using System.Diagnostics;

namespace BingBong.Engine;

/// <summary>
/// The heart: one dedicated thread, one frame every 20 ms on the monotonic clock.
/// Frame n is due at start + n * 20 ms, so a late wake-up never adds up to drift.
/// </summary>
public sealed class AudioLoop(Mixer mixer, Ring output) : IHostedService
{
    private const int MaxBehindMs = 200;
    private readonly float[] _frame = new float[Audio.Frame];
    private Thread? _thread;
    private volatile bool _run;
    private long _frames, _skipped, _dropped, _lastTick, _allocated, _slowestTicks;

    public long Frames => Volatile.Read(ref _frames);
    /// <summary>Frames lost because the whole PC stood still for more than 200 ms.</summary>
    public long Skipped => Volatile.Read(ref _skipped);
    /// <summary>Frames the encoder did not take in time.</summary>
    public long Dropped => Volatile.Read(ref _dropped);
    /// <summary>Bytes allocated by the loop since its first second. Must stay 0.</summary>
    public long Allocated => Volatile.Read(ref _allocated);
    public double SlowestMs => Volatile.Read(ref _slowestTicks) * 1000.0 / Stopwatch.Frequency;
    public bool Alive => _run && Stopwatch.GetElapsedTime(Volatile.Read(ref _lastTick)) < TimeSpan.FromSeconds(1);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _run = true;
        _lastTick = Stopwatch.GetTimestamp();
        _thread = new Thread(Run) { IsBackground = true, Name = "audio", Priority = ThreadPriority.Highest };
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _run = false;
        _thread?.Join(1000);
        return Task.CompletedTask;
    }

    private void Run()
    {
        var start = Stopwatch.GetTimestamp();
        long due = 0, baseline = 0;
        while (_run)
        {
            var now = Stopwatch.GetTimestamp();
            var waitMs = (start + due * Stopwatch.Frequency / Audio.FramesPerSecond - now) * 1000 / Stopwatch.Frequency;
            if (waitMs > 0) Thread.Sleep((int)waitMs);
            else if (waitMs < -MaxBehindMs)
            {
                var lost = -waitMs * Audio.FramesPerSecond / 1000;
                due += lost;
                Volatile.Write(ref _skipped, _skipped + lost);
            }

            now = Stopwatch.GetTimestamp();
            mixer.Render(_frame);
            if (!output.Write(_frame)) Volatile.Write(ref _dropped, _dropped + 1);
            due++;

            var end = Stopwatch.GetTimestamp();
            Volatile.Write(ref _lastTick, end);
            Volatile.Write(ref _frames, _frames + 1);
            if (_frames == Audio.FramesPerSecond) baseline = GC.GetAllocatedBytesForCurrentThread();
            else if (_frames > Audio.FramesPerSecond)
            {
                Volatile.Write(ref _allocated, GC.GetAllocatedBytesForCurrentThread() - baseline);
                if (end - now > _slowestTicks) Volatile.Write(ref _slowestTicks, end - now);
            }
        }
    }
}
