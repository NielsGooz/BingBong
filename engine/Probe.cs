using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BingBong.Engine;

/// <summary>Opens a stream for a moment and reports whether real sound comes out, not only an HTTP answer.</summary>
public static class Probe
{
    public static async Task<string> Listen(string url, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        var info = new ProcessStartInfo("ffmpeg") { RedirectStandardOutput = true };
        foreach (var a in (string[])["-nostdin", "-loglevel", "quiet", .. Decoder.NetworkOptions, "-i", url, "-vn", "-t", "3", "-f", "f32le", "-ar", "48000", "-ac", "2", "pipe:1"])
            info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        float peak = 0;
        long total = 0;
        try
        {
            var bytes = new byte[8192];
            for (int n; (n = await process.StandardOutput.BaseStream.ReadAtLeastAsync(bytes, bytes.Length, false, limit.Token)) > 0;)
            {
                total += n;
                foreach (var v in MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, n & ~3))) if (float.IsFinite(v)) peak = Math.Max(peak, Math.Abs(v));
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { /* Too slow: judge what came in. */ }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
        return total == 0 ? "failed" : peak > 0.003f ? "sound" : "silent";
    }
}
