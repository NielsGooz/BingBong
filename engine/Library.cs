using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BingBong.Engine;

/// <summary>A song in a playlist. Id is the name of its file in the library, Gain brings it to the loudness of the others, in dB.</summary>
public sealed record Item(string Id, double Gain);

/// <summary>What is known about a file after listening to it. Null means that it has no sound that can be played.</summary>
public sealed record Inspected(double Seconds, string? Title, string? Artist, double Loudness);

/// <summary>The uploaded files. The API puts them there, the engine only reads.</summary>
public sealed partial class Library(string folder)
{
    public const int MostEffectSeconds = 30;
    private readonly SemaphoreSlim _one = new(1);

    /// <summary>Only sound formats, and only this one file. A playlist or a video project could point to other files on this machine.</summary>
    private static readonly string[] Careful =
        ["-protocol_whitelist", "file", "-format_whitelist", "mp3,wav,w64,flac,ogg,mov,mp4,m4a,aac,aiff,matroska,webm,asf"];

    public static bool IsId(string? id) => id is not null && Name().IsMatch(id);

    /// <summary>The options that open a file from the library.</summary>
    public IEnumerable<string> Open(string id) => [.. Careful, "-i", Path.Combine(folder, id)];

    /// <summary>Reads the length and the names, and measures the loudness of the first ten minutes.</summary>
    public async Task<Inspected?> Inspect(string id, CancellationToken stop)
    {
        // One at a time: uploads must not take the processor away from the sound.
        await _one.WaitAsync(stop);
        try
        {
            var (about, _) = await Run("ffprobe", ["-v", "error", "-show_entries", "format=duration:format_tags:stream_tags", "-of", "json", .. Open(id)], stop);
            using var json = JsonDocument.Parse(about.Length == 0 ? "{}"u8.ToArray() : about);
            if (!json.RootElement.TryGetProperty("format", out var format)
                || !format.TryGetProperty("duration", out var d) || !double.TryParse(d.GetString(), CultureInfo.InvariantCulture, out var seconds)) return null;
            var (_, heard) = await Run("ffmpeg", ["-nostdin", "-hide_banner", "-nostats", "-t", "600", .. Open(id), "-map", "0:a:0", "-af", "ebur128=framelog=quiet", "-f", "null", "-"], stop);
            // Silence measures -70 or nothing at all.
            if (Loudness().Matches(heard).LastOrDefault() is not { } m || !double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var loudness) || loudness <= -69) return null;
            string? Tag(string name) => Elements(json.RootElement).SelectMany(e => e.TryGetProperty("tags", out var t) ? t.EnumerateObject() : [])
                .FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } v && v.GetString()!.Trim() is { Length: > 0 } s ? s : null;
            return new(seconds, Tag("title"), Tag("artist"), loudness);
        }
        finally
        {
            _one.Release();
        }

        static IEnumerable<JsonElement> Elements(JsonElement root) =>
            [root.GetProperty("format"), .. root.TryGetProperty("streams", out var s) ? s.EnumerateArray() : default];
    }

    /// <summary>Reads a whole sound effect into memory, with its highest peak at the same level as the built-in ones.</summary>
    public async Task<float[]?> Effect(string id, CancellationToken stop)
    {
        var (bytes, _) = await Run("ffmpeg",
            ["-nostdin", "-loglevel", "error", .. Open(id), "-map", "0:a:0", "-t", $"{MostEffectSeconds}", "-f", "f32le", "-ar", $"{Audio.Rate}", "-ac", $"{Audio.Channels}", "pipe:1"], stop);
        var samples = MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, bytes.Length / 8 * 8)).ToArray();
        return Shot.Level(samples) ? samples : null;
    }

    private static async Task<(byte[] Output, string Said)> Run(string program, string[] arguments, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        try
        {
            using var output = new MemoryStream();
            var said = process.StandardError.ReadToEndAsync(limit.Token);
            await process.StandardOutput.BaseStream.CopyToAsync(output, limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return (output.ToArray(), await said);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z")]
    private static partial Regex Name();
    [GeneratedRegex(@"\bI:\s+(-?[\d.]+) LUFS")]
    private static partial Regex Loudness();
}

/// <summary>Walks through a playlist, round after round. The list can change while it plays.</summary>
public sealed class Reel
{
    private readonly Lock _gate = new();
    private Item[] _items = [];
    private bool _shuffle;
    private List<Item> _round = [];
    private int _at;

    public Reel(Item[] items, bool shuffle) => Set(items, shuffle);

    /// <summary>The same list, starting after the song that is heard now.</summary>
    public Reel(Reel old, string heard)
    {
        lock (old._gate) (_items, _shuffle, _round, _at) = (old._items, old._shuffle, [.. old._round], old._at);
        // The decoder runs some seconds ahead, so it may have the next song in hand already. That one is still to be heard.
        if (_at > 0 && heard != "" && _round[_at - 1].Id != heard) _at--;
    }

    public void Set(Item[] items, bool shuffle)
    {
        lock (_gate)
        {
            if (shuffle == _shuffle && items.AsSpan().SequenceEqual(_items)) return;
            var last = _at > 0 ? _round[_at - 1] : null;
            (_items, _shuffle) = (items, shuffle);
            Deal(last);
            // In list order the next song is the one after the last.
            if (!shuffle && last is not null) _at = _round.FindIndex(i => i.Id == last.Id) + 1;
        }
    }

    public Item? Next()
    {
        lock (_gate)
        {
            if (_at >= _round.Count) Deal(_round.LastOrDefault());
            return _round.Count == 0 ? null : _round[_at++];
        }
    }

    private void Deal(Item? last)
    {
        _round = [.. _items];
        _at = 0;
        if (!_shuffle) return;
        Random.Shared.Shuffle(CollectionsMarshal.AsSpan(_round));
        // Never the same song twice in a row.
        if (_round.Count > 1 && _round[0].Id == last?.Id) (_round[0], _round[^1]) = (_round[^1], _round[0]);
    }
}
