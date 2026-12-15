using System.Net;
using Microsoft.EntityFrameworkCore;

namespace BingBong.Api;

public sealed record SoundView(string Id, bool Effect, string Title, string? Artist, double Seconds, bool BuiltIn);
public sealed record PlaylistView(string Id, bool Shuffle, string[] Tracks);
public sealed record LibraryView(SoundView[] Sounds, PlaylistView[] Playlists);

/// <summary>Uploaded music and sound effects, and what is in each playlist. The name and colour of a playlist are with the stations.</summary>
public sealed class Library(IDbContextFactory<Db> db, IHttpClientFactory http, IConfiguration config, TimeProvider clock)
{
    public const long MostBytes = 300_000_000;
    private const int MostEffectSeconds = 30;
    /// <summary>The loudness every song is brought to, in LUFS. Dutch music stations are about this loud.</summary>
    private const double Target = -12;

    /// <summary>The engine calculates these itself, under the same names.</summary>
    private static readonly SoundView[] BuiltIn =
    [
        new("break-bell", true, "Break bell", null, 3.5, true), new("break-over", true, "Break over", null, 4, true),
        new("day-end", true, "End of the day", null, 6, true), new("gong", true, "Gong", null, 7, true), new("alarm", true, "Alarm", null, 4, true),
    ];

    private readonly string _folder = config["LIBRARY"] ?? "/library";
    private readonly long _room = (long)(config.GetValue("LIBRARY_GB", 20.0) * 1e9);
    private readonly Lock _gate = new();
    // Asked every second for the engine's orders, so it is kept in memory.
    private volatile Dictionary<string, Sound> _sounds = [];
    private volatile Dictionary<string, Playlist> _playlists = [];

    public LibraryView View => new(
        [.. BuiltIn, .. _sounds.Values.OrderBy(s => s.At).Select(s => new SoundView(s.Id, s.Effect, s.Title, s.Artist, s.Seconds, false))],
        [.. _playlists.Values.Select(p => new PlaylistView(p.Id, p.Shuffle, [.. p.Tracks]))]);

    public void Load()
    {
        Directory.CreateDirectory(_folder);
        // An upload that was cut off leaves its file behind.
        foreach (var left in Directory.EnumerateFiles(_folder, "new-*")) File.Delete(left);
        Read();
    }

    private void Read()
    {
        using var d = db.CreateDbContext();
        _sounds = d.Sounds.AsNoTracking().ToDictionary(s => s.Id);
        _playlists = d.Playlists.AsNoTracking().ToDictionary(p => p.Id);
    }

    public Sound? Song(string id) => _sounds.GetValueOrDefault(id);
    public SoundView? Effect(string? id) => View.Sounds.FirstOrDefault(s => s.Effect && s.Id == id);

    /// <summary>What the engine needs to play a playlist. Null when there is nothing in it.</summary>
    public (Item[] Items, bool Shuffle)? Play(string playlist)
    {
        if (_playlists.GetValueOrDefault(playlist) is not { } p) return null;
        var sounds = _sounds;
        Item[] items = [.. p.Tracks.Select(sounds.GetValueOrDefault).OfType<Sound>().Select(s => new Item(s.Id, s.Gain))];
        return items.Length == 0 ? null : (items, p.Shuffle);
    }

    /// <summary>Stores a file. The engine listens to it first, so only files with real sound get in.</summary>
    public async Task<Sound> Add(Stream body, long length, string name, bool effect, User by, CancellationToken stop)
    {
        if (length > MostBytes) throw new Refused("A file can be 300 MB at most.", 413);
        if (_sounds.Values.Sum(s => s.Bytes) + length > _room) throw new Refused($"The library is full. It may hold {_room / 1e9:0.#} GB. Delete something first.", 409);
        if (_sounds.Count >= 5000) throw new Refused("There is room for 5000 files. Delete something first.", 409);
        var id = "new-" + Guid.NewGuid().ToString("N");
        var file = Path.Combine(_folder, id);
        try
        {
            await using (var target = File.Create(file)) await body.CopyToAsync(target, stop);
            if (new FileInfo(file).Length != length) throw new Refused("The file did not arrive completely. Try again.");
            Inspected about;
            try
            {
                using var answer = await http.CreateClient("engine").PostAsJsonAsync("/inspect", new { id }, stop);
                if (answer.StatusCode == HttpStatusCode.BadRequest) throw new Refused("There is no sound in this file that BingBong can play.");
                about = (await answer.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Inspected>(stop))!;
            }
            catch (HttpRequestException)
            {
                throw new Refused("The sound engine does not answer. Try again in a moment.", 503);
            }
            if (effect && about.Seconds > MostEffectSeconds) throw new Refused($"A sound effect can be {MostEffectSeconds} seconds at most. This one is {about.Seconds:0} seconds.");
            if (!effect && about.Seconds < 1) throw new Refused("This is too short to be a song.");
            var (title, artist) = Names(name, effect ? null : about.Title, about.Artist);
            var sound = new Sound
            {
                Id = id[4..], Effect = effect, Title = title, Artist = effect ? null : artist, Seconds = Math.Round(about.Seconds, 1),
                Gain = Math.Round(Math.Clamp(Target - about.Loudness, -12, 12), 1), Bytes = length, At = clock.GetUtcNow().ToUnixTimeMilliseconds(), By = by.Name,
            };
            File.Move(file, Path.Combine(_folder, sound.Id));
            file = Path.Combine(_folder, sound.Id);
            Save(d => d.Sounds.Add(sound));
            return sound;
        }
        catch
        {
            File.Delete(file);
            throw;
        }
    }

    /// <summary>The names inside the file, or else the file name. "Artist - Title.mp3" is read as such.</summary>
    public static (string Title, string? Artist) Names(string file, string? title, string? artist)
    {
        static string Cut(string s) => s.Length > 120 ? s[..120] : s;
        if (title is not null) return (Cut(title), artist is null ? null : Cut(artist));
        var plain = Path.GetFileNameWithoutExtension(file.Split('/', '\\')[^1]).Replace('_', ' ').Trim();
        if (plain == "") plain = "No name";
        return TrackText.Read(plain, "") is { Song: true } parts ? (Cut(parts.Title), Cut(parts.Artist!)) : (Cut(plain), artist is null ? null : Cut(artist));
    }

    /// <summary>Deletes a file for good, and takes it out of every playlist.</summary>
    public Sound Delete(string id)
    {
        var sound = Song(id) ?? throw new Refused("This file no longer exists.", 404);
        Save(d =>
        {
            foreach (var p in d.Playlists.AsEnumerable().Where(p => p.Tracks.Contains(id))) p.Tracks = [.. p.Tracks.Where(t => t != id)];
            d.Sounds.Remove(sound);
        });
        // The engine can have it open. On Linux it then plays to its end.
        File.Delete(Path.Combine(_folder, id));
        return sound;
    }

    public void SavePlaylist(string id, bool shuffle, string[] tracks)
    {
        if (tracks is null || tracks.Length > 2000) throw new Refused("A playlist has room for 2000 songs.");
        if (tracks.Distinct().Count() != tracks.Length) throw new Refused("A song can be in a playlist once.");
        if (tracks.Any(t => Song(t) is not { Effect: false })) throw new Refused("One of these songs no longer exists.", 409);
        Save(d =>
        {
            if (d.Playlists.Find(id) is { } p) (p.Shuffle, p.Tracks) = (shuffle, [.. tracks]);
            else d.Playlists.Add(new Playlist { Id = id, Shuffle = shuffle, Tracks = [.. tracks] });
        });
    }

    public void DeletePlaylist(string id) => Save(d =>
    {
        if (d.Playlists.Find(id) is { } p) d.Playlists.Remove(p);
    });

    private void Save(Action<Db> change)
    {
        lock (_gate)
        {
            using var d = db.CreateDbContext();
            change(d);
            d.SaveChanges();
            Read();
        }
    }

    private sealed record Inspected(double Seconds, string? Title, string? Artist, double Loudness);
}
