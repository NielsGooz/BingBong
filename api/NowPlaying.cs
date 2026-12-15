using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;

namespace BingBong.Api;

/// <summary>What plays now. A programme has the broadcaster in the place of the artist. Cover is a path on this server.</summary>
public sealed record Track(string StationId, string Title, string? Artist, string? Cover);

/// <summary>Reads the one line of text that stations send. They all do it their own way.</summary>
public static partial class TrackText
{
    public sealed record Parts(string Title, string? Artist, bool Song);

    /// <summary>"Artist - Title" is a song. "NPO Radio 2 - Met Morad - PowNed" starts with the station, so it is a programme.</summary>
    public static Parts? Read(string raw, string stationName)
    {
        var parts = raw.Split([" - ", " – "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        if (parts.Length == 1) return new(parts[0], null, false);
        if (Plain(parts[0]) == Plain(stationName)) return new(parts[1], parts.Length > 2 ? string.Join(", ", parts[2..]).Replace(",", ", ").Replace(",  ", ", ") : null, false);
        return new(string.Join(" - ", parts[1..]), parts[0], true);
    }

    /// <summary>Only what matters for comparing: no accents, capitals, punctuation or text in brackets.</summary>
    public static string Plain(string s)
    {
        var plain = new StringBuilder();
        foreach (var c in Brackets().Replace(s, "").Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(c));
        return plain.ToString();
    }

    /// <summary>The first of several artists. Stations and shops join the others in different ways.</summary>
    public static string First(string artist) => Plain(Joined().Split(artist)[0]);

    public static string Search(string s) => Brackets().Replace(s, " ").Trim();

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Brackets();
    [GeneratedRegex(@"\s+(?:&|x|ft\.?|feat\.?|featuring|vs\.?|and|en|with)\s+|,|\+", RegexOptions.IgnoreCase)]
    private static partial Regex Joined();
}

/// <summary>Looks up album covers by artist and title. Only that text goes out. Pages get the picture from this server.</summary>
public sealed class Covers(IHttpClientFactory http, IConfiguration config, ILogger<Covers> log)
{
    private const int Most = 200;
    private const int MostBytes = 2_000_000;
    /// <summary>Swapped: the station sent the title first.</summary>
    public sealed record Found(string Artist, string Title, bool Swapped, string? Cover);
    public sealed record Picture(string Type, byte[] Bytes);
    private sealed record Song(string? ArtistName, string? TrackName, string? ArtworkUrl100);
    private sealed record Answer(Song[] Results);

    // Empty switches the lookup off.
    private readonly string _shop = (config["COVERS"] ?? "https://itunes.apple.com").TrimEnd('/');
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Found?> _found = [];
    private readonly Dictionary<string, Picture> _pictures = [];
    private readonly Queue<string> _foundOrder = [], _pictureOrder = [];

    public Picture? Get(string id)
    {
        lock (_gate) return _pictures.GetValueOrDefault(id);
    }

    /// <summary>Null when the shop does not know this song, or cannot be reached.</summary>
    public async Task<Found?> Find(string artist, string title, CancellationToken stop)
    {
        if (_shop == "") return null;
        var key = $"{artist}\n{title}";
        lock (_gate) if (_found.TryGetValue(key, out var known) && (known?.Cover is not { } c || _pictures.ContainsKey(c["/api/covers/".Length..]))) return known;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            var client = http.CreateClient("covers");
            var term = Uri.EscapeDataString($"{TrackText.Search(artist)} {TrackText.Search(title)}");
            // Not GetFromJsonAsync: the shop answers as text/javascript.
            var answer = JsonSerializer.Deserialize<Answer>(await client.GetStringAsync($"{_shop}/search?term={term}&entity=song&limit=10&country=NL", limit.Token), JsonSerializerOptions.Web);
            var found = Choose(answer?.Results ?? [], artist, title) is var (song, swapped)
                ? new Found(song.ArtistName!, song.TrackName!, swapped, await Fetch(client, song.ArtworkUrl100, limit.Token))
                : null;
            lock (_gate) Keep(_found, _foundOrder, key, found);
            return found;
        }
        catch (Exception e) when (!stop.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or JsonException)
        {
            log.LogWarning("No cover: {Message}", e.Message);
            return null;
        }
    }

    private static (Song, bool)? Choose(Song[] songs, string artist, string title)
    {
        // "All I Want For Christmas" is the song that ends with "Is You". Enough of the same start counts, with the same artist.
        static bool Same(string a, string b, bool exact) => a == b || !exact && a.Length >= 12 && b.Length >= 12 && a[..12] == b[..12];
        static bool Is(Song s, string artist, string title, bool exact) =>
            Same(TrackText.Plain(s.TrackName!), TrackText.Plain(title), exact) && TrackText.First(artist) is { Length: > 0 } a && TrackText.Plain(s.ArtistName!) is var b && (b.Contains(a) || a.Contains(TrackText.First(s.ArtistName!)));
        var known = songs.Where(s => s is { ArtistName.Length: > 0, TrackName.Length: > 0 }).ToArray();
        foreach (var exact in (bool[])[true, false])
        {
            if (known.FirstOrDefault(s => Is(s, artist, title, exact)) is { } straight) return (straight, false);
            if (known.FirstOrDefault(s => Is(s, title, artist, exact)) is { } turned) return (turned, true);
        }
        return null;
    }

    private async Task<string?> Fetch(HttpClient client, string? url, CancellationToken stop)
    {
        // The address comes from outside, so only the shop itself and its picture servers are allowed.
        if (!Uri.TryCreate(url?.Replace("100x100bb", "600x600bb"), UriKind.Absolute, out var at)
            || !(at is { Scheme: "https" } && at.Host.EndsWith(".mzstatic.com", StringComparison.Ordinal)) && at.GetLeftPart(UriPartial.Authority) != _shop) return null;
        using var answer = await client.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, stop);
        if (!answer.IsSuccessStatusCode || answer.Content.Headers.ContentLength is not (> 0 and <= MostBytes)) return null;
        var bytes = await answer.Content.ReadAsByteArrayAsync(stop);
        if (Pictures.TypeOf(bytes) is not { } type) return null;
        var id = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        lock (_gate) Keep(_pictures, _pictureOrder, id, new(type, bytes));
        return $"/api/covers/{id}";
    }

    private static void Keep<T>(Dictionary<string, T> all, Queue<string> order, string key, T value)
    {
        if (!all.ContainsKey(key)) order.Enqueue(key);
        all[key] = value;
        if (order.Count > Most) all.Remove(order.Dequeue());
    }
}

public static class Pictures
{
    /// <summary>Looks at the bytes, not at what the sender says. No SVG: that can carry scripts.</summary>
    public static string? TypeOf(ReadOnlySpan<byte> b) =>
        b.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]) ? "image/png"
        : b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : b.Length > 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;
}

/// <summary>Turns the station's text into a track for the pages. The text goes out at once, the cover follows when it is found.</summary>
public sealed class NowPlaying(Radio radio, Library library, Covers covers, IHubContext<RadioHub> hub) : BackgroundService
{
    private sealed record Heard(string StationId, string Text);
    private readonly Channel<Heard?> _heard = Channel.CreateBounded<Heard?>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    /// <summary>Stations that send the title first, as the cover lookup showed. Helps with the songs it does not know.</summary>
    private readonly Dictionary<string, bool> _swapped = [];
    private Heard? _last;
    private volatile Track? _track;

    public Track? Track => _track;

    /// <summary>Called for every engine state. Only a new text counts.</summary>
    public void Hear(string? stationId, string? text)
    {
        var heard = stationId is null || string.IsNullOrWhiteSpace(text) ? null : new Heard(stationId, text);
        if (heard == _last) return;
        _last = heard;
        _heard.Writer.TryWrite(heard);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var heard in _heard.Reader.ReadAllAsync(stop))
        {
            var station = radio.View.Radio.Stations.FirstOrDefault(s => s.Id == heard?.StationId);
            if (heard is null || station is null || Read(heard.Text, station) is not { } parts)
            {
                await Show(null, stop);
                continue;
            }
            if (!parts.Song)
            {
                await Show(new(station.Id, parts.Title, parts.Artist, null), stop);
                continue;
            }
            var (artist, title) = _swapped.GetValueOrDefault(station.Id) ? (parts.Title, parts.Artist!) : (parts.Artist!, parts.Title);
            await Show(new(station.Id, title, artist, null), stop);
            if (await covers.Find(artist, title, stop) is not { } found) continue;
            if (found.Swapped)
            {
                (artist, title) = (title, artist);
                _swapped[station.Id] = !_swapped.GetValueOrDefault(station.Id);
            }
            // The station's own text stays, unless it is all in capitals.
            static string Best(string sent, string known) => sent.Any(char.IsLower) ? sent : known;
            await Show(new(station.Id, Best(title, found.Title), Best(artist, found.Artist), found.Cover), stop);
        }
    }

    /// <summary>For a playlist the engine names the file, and the library knows the song.</summary>
    private TrackText.Parts? Read(string text, Station station) =>
        station.Url != Station.Playlist ? TrackText.Read(text, station.Name)
        : library.Song(text) is { } song ? new(song.Title, song.Artist, song.Artist is not null)
        : null;

    private async Task Show(Track? track, CancellationToken stop)
    {
        _track = track;
        await hub.Clients.All.SendAsync("track", track, stop);
    }
}
