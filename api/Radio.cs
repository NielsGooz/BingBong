using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;

namespace BingBong.Api;

/// <summary>
/// Logo changes with the picture, so pages know when to fetch it again. Null means there is none.
/// A playlist is a station too, with a fixed word as address. So it can be chosen and planned like any other.
/// </summary>
public sealed record Station(string Id, string Name, string Url, string Color, string? Logo = null)
{
    public const string Playlist = "playlist:";
}
/// <summary>Day 0 is Monday. Times are minutes since local midnight, the end is exclusive, 1440 is midnight.</summary>
public sealed record Slot(string Id, int Day, int Start, int End, string StationId);
public sealed record Preset(string Name, float[] Gains);
/// <summary>A sound effect at a fixed minute of the day, also while the plan is off or the music is paused.</summary>
public sealed record Alarm(string Id, int[] Days, int Minute, string EffectId, bool On);

/// <summary>Everything people can set. PlanVersion counts changes to blocks and stations, so two editors cannot overwrite each other unseen.</summary>
public sealed record RadioState(
    bool Paused, float Volume, float[] Eq, Preset[] Presets, Station[] Stations, Slot[] Slots, bool PlanOn, string? Picked, long PlanVersion,
    Alarm[] Alarms, int Turn)
{
    private const string Triton = "https://playerservices.streamtheworld.com/api/livestream-redirect/";

    /// <summary>A fresh install starts silent: no station chosen, no plan.</summary>
    public static RadioState Fresh { get; } = new(false, 0.7f, new float[10], [],
    [
        new("npo1", "NPO Radio 1", "https://icecast.omroep.nl/radio1-bb-mp3", "#6aa5ff"),
        new("npo2", "NPO Radio 2", "https://icecast.omroep.nl/radio2-bb-mp3", "#ff9a4a"),
        new("3fm", "NPO 3FM", "https://icecast.omroep.nl/3fm-bb-mp3", "#ffd84f"),
        new("qmusic", "Qmusic", "https://stream.qmusic.nl/qmusic/mp3", "#ff7fb4"),
        new("538", "Radio 538", Triton + "RADIO538.mp3", "#b197ff"),
        new("sky", "Sky Radio", Triton + "SKYRADIO.mp3", "#5edcff"),
        new("radio10", "Radio 10", Triton + "RADIO10.mp3", "#9be67c"),
        new("slam", "SLAM!", "https://stream.slam.nl/slam_mp3", "#f6efd9"),
    ], [], false, null, 1, [], 0);

    /// <summary>The plan is strict: while it is on, only the plan decides, and an empty block is silence.</summary>
    public string? WantedAt(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!PlanOn) return Picked;
        var (day, minute) = Local(now, zone);
        return Slots.FirstOrDefault(s => s.Day == day && s.Start <= minute && minute < s.End)?.StationId;
    }

    public Alarm[] AlarmsAt(DateTimeOffset now, TimeZoneInfo zone)
    {
        var (day, minute) = Local(now, zone);
        return [.. Alarms.Where(a => a.On && a.Minute == minute && a.Days.Contains(day))];
    }

    private static (int Day, int Minute) Local(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        return (((int)local.DayOfWeek + 6) % 7, local.Hour * 60 + local.Minute);
    }
}

public sealed record Item(string Id, double Gain);
/// <summary>A station has a Url. A playlist has Items, and Turn goes up to skip a song.</summary>
public sealed record Source(string Id, string? Url, Item[]? Items = null, bool Shuffle = false, int Turn = 0);
public sealed record Desired(string Token, bool Paused, float Volume, float[] Eq, Source? Source);
/// <summary>A higher revision is newer. Pages get views over two roads, so they can arrive out of order.</summary>
public sealed record RadioView(RadioState Radio, string? StationId, long Revision);

/// <summary>A request that cannot be done, with a text for the user.</summary>
public sealed class Refused(string message, int status = 400) : Exception(message)
{
    public int Status => status;
}

/// <summary>The one shared state. Changes go one at a time and are saved before anyone sees them.</summary>
public sealed partial class Radio(IDbContextFactory<Db> db, TimeProvider clock, IConfiguration config, Library library)
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(config["TIME_ZONE"] ?? "Europe/Amsterdam");
    private readonly Lock _gate = new(); // Never held during disk access: the engine and the pages wait for it.
    private readonly Lock _saving = new(); // One change at a time.
    private RadioState _state = RadioState.Fresh;
    private string? _station;
    // Starts at the clock, so a restarted API never counts lower than before.
    private long _revision = clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>New views for the pages. Only the newest matters, so an older unread one is dropped.</summary>
    public Channel<RadioView> Views { get; } = Channel.CreateBounded<RadioView>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    /// <summary>Tells the engine link that there is something new to send.</summary>
    public Channel<bool> Changed { get; } = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

    public RadioView View
    {
        get
        {
            lock (_gate) return new(_state, _state.WantedAt(clock.GetUtcNow(), _zone), _revision);
        }
    }

    public void Load()
    {
        using var d = db.CreateDbContext();
        if (d.Settings.Find("radio") is not { } saved) return;
        var state = JsonSerializer.Deserialize<RadioState>(saved.Value)!;
        _state = state with { Alarms = state.Alarms ?? [] }; // Saved before there were alarms.
    }

    /// <summary>The sound first, then the disk: on a busy computer saving can take seconds. The caller still waits for it. A change that cannot be saved is undone.</summary>
    private void Change(Func<RadioState, RadioState> change)
    {
        lock (_saving)
        {
            var old = _state;
            var next = change(old);
            Use(next);
            try
            {
                using var d = db.CreateDbContext();
                var json = JsonSerializer.Serialize(next);
                if (d.Settings.Find("radio") is { } row) row.Value = json;
                else d.Settings.Add(new Setting { Id = "radio", Value = json });
                d.SaveChanges();
            }
            catch
            {
                Use(old);
                throw;
            }
        }
    }

    private void Use(RadioState state)
    {
        lock (_gate)
        {
            _state = state;
            _revision++;
            Views.Writer.TryWrite(View);
        }
        Changed.Writer.TryWrite(true);
    }

    /// <summary>What the engine must do now. Asked every second, so a block starts and ends on time, also after sleep or a clock change.</summary>
    public Desired Desired()
    {
        RadioView view;
        lock (_gate)
        {
            view = View;
            if (view.StationId != _station)
            {
                _station = view.StationId;
                _revision++;
                Views.Writer.TryWrite(View);
            }
        }
        var s = view.Radio;
        var station = s.Stations.FirstOrDefault(x => x.Id == view.StationId);
        var source = station is null ? null
            : station.Url != Station.Playlist ? new Source(station.Id, station.Url)
            : library.Play(station.Id) is { } list ? new Source(station.Id, null, list.Items, list.Shuffle, s.Turn)
            : null;
        var orders = new Desired("", s.Paused, s.Volume, s.Eq, source);
        return orders with { Token = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(orders)))[..16] };
    }

    // ---------------------------------------------------------------- the changes themselves

    public void Pause(bool paused) => Change(s => s with { Paused = paused });

    public void SetVolume(float volume)
    {
        if (volume is not (>= 0 and <= 1)) throw new Refused("The volume must be from 0 to 100.");
        Change(s => s with { Volume = volume });
    }

    public Station Tune(string id)
    {
        Station? station = null;
        Change(s =>
        {
            if (s.PlanOn) throw new Refused("The week plan decides what plays. Switch it off to choose a station yourself.", 409);
            station = s.Stations.FirstOrDefault(x => x.Id == id) ?? throw new Refused("This station no longer exists.", 404);
            return s with { Picked = id, Paused = false };
        });
        return station!;
    }

    /// <summary>Goes to the next song. Also with the plan on: the plan decides which playlist sounds, not which song.</summary>
    public void Skip() => Change(s =>
        s.Stations.Any(x => x.Url == Station.Playlist && x.Id == s.WantedAt(clock.GetUtcNow(), _zone)) ? s with { Turn = s.Turn + 1 }
        : throw new Refused("Only a song from a playlist can be skipped.", 409));

    public Alarm[] AlarmsNow()
    {
        lock (_gate) return _state.AlarmsAt(clock.GetUtcNow(), _zone);
    }

    public void SetAlarms(Alarm[] alarms, long version) => Change(s =>
    {
        CheckVersion(s, version);
        if (alarms.Length > 100) throw new Refused("There is room for 100 alarms.");
        if (alarms.DistinctBy(x => x.Id).Count() != alarms.Length) throw new Refused("Two alarms have the same id.");
        foreach (var x in alarms)
        {
            if (x.Id is not { Length: > 0 and <= 40 } || x.Minute is < 0 or >= 1440) throw new Refused("An alarm has a time that cannot be right.");
            if (x.Days is not { Length: > 0 } || x.Days.Any(d => d is < 0 or > 6)) throw new Refused("Pick at least one day.");
            if (library.Effect(x.EffectId) is null) throw new Refused("An alarm uses a sound that no longer exists.");
        }
        return s with { Alarms = alarms, PlanVersion = s.PlanVersion + 1 };
    });

    /// <summary>Puts a playlist on the dial, after the stations, or changes its name and colour.</summary>
    public void SetPlaylist(string id, string name, string color) => Change(s =>
    {
        var old = s.Stations.FirstOrDefault(x => x.Id == id);
        if (old is not null && old.Url != Station.Playlist) throw new Refused("This is a station, not a playlist.", 409);
        if (old is null && s.Stations.Length >= 60) throw new Refused("There is room for 60 stations and playlists.");
        var made = new Station(id, name?.Trim() ?? "", Station.Playlist, color, old?.Logo);
        CheckStation(made);
        return s with { Stations = old is null ? [.. s.Stations, made] : [.. s.Stations.Select(x => x.Id == id ? made : x)], PlanVersion = s.PlanVersion + 1 };
    });

    /// <summary>Takes a playlist off the dial and out of the week plan.</summary>
    public string RemovePlaylist(string id)
    {
        var name = "";
        Change(s =>
        {
            name = s.Stations.FirstOrDefault(x => x.Id == id && x.Url == Station.Playlist)?.Name ?? throw new Refused("This playlist no longer exists.", 404);
            return Only(s, [.. s.Stations.Where(x => x.Id != id)]);
        });
        ForgetLogos();
        return name;
    }

    public void SetEq(float[] gains)
    {
        CheckGains(gains);
        Change(s => s with { Eq = gains });
    }

    public void SavePreset(string name, float[] gains)
    {
        if (name != name.Trim() || name.Length is < 1 or > 16) throw new Refused("A preset name has 1 to 16 characters.");
        CheckGains(gains);
        Change(s =>
        {
            var rest = s.Presets.Where(p => p.Name != name).ToArray();
            if (rest.Length >= 20) throw new Refused("There is room for 20 presets. Delete one first.");
            return s with { Presets = [.. rest, new(name, gains)] };
        });
    }

    public void DeletePreset(string name) => Change(s => s with { Presets = [.. s.Presets.Where(p => p.Name != name)] });

    /// <summary>Switching the plan off keeps what is playing.</summary>
    public void SwitchPlan(bool on) => Change(s => s with
    {
        PlanOn = on,
        Picked = on ? s.Picked : s.WantedAt(clock.GetUtcNow(), _zone) ?? s.Picked,
    });

    public void SetSlots(Slot[] slots, long version) => Change(s =>
    {
        CheckVersion(s, version);
        if (slots.Length > 700) throw new Refused("That is too many blocks.");
        if (slots.DistinctBy(x => x.Id).Count() != slots.Length) throw new Refused("Two blocks have the same id.");
        var known = s.Stations.Select(x => x.Id).ToHashSet();
        foreach (var x in slots)
        {
            if (x.Day is < 0 or > 6 || x.Start < 0 || x.End > 1440 || x.Start >= x.End || x.Id is not { Length: > 0 and <= 40 }) throw new Refused("A block has times that cannot be right.");
            if (!known.Contains(x.StationId)) throw new Refused("A block uses a station that no longer exists.");
            if (slots.Any(o => o.Id != x.Id && o.Day == x.Day && o.Start < x.End && x.Start < o.End)) throw new Refused("Two blocks overlap.");
        }
        return s with { Slots = slots, PlanVersion = s.PlanVersion + 1 };
    });

    public void SetStations(Station[] stations, long version)
    {
        ChangeStations(stations, version);
        ForgetLogos();
    }

    private void ForgetLogos()
    {
        var known = View.Radio.Stations.Select(x => x.Id).ToArray();
        using var d = db.CreateDbContext();
        d.Logos.Where(l => !known.Contains(l.Id)).ExecuteDelete();
    }

    private void ChangeStations(Station[] stations, long version) => Change(s =>
    {
        CheckVersion(s, version);
        // Playlists belong to the library. Here they stay as they are, whatever the page sends along.
        stations = [.. stations.Where(x => x.Url != Station.Playlist), .. s.Stations.Where(x => x.Url == Station.Playlist)];
        if (stations.Length > 60) throw new Refused("There is room for 60 stations and playlists.");
        if (stations.DistinctBy(x => x.Id).Count() != stations.Length) throw new Refused("Two stations have the same id.");
        foreach (var x in stations) CheckStation(x);
        // Logos have their own command, so what a page sends along here does not count.
        return Only(s, [.. stations.Select(x => x with { Logo = s.Stations.FirstOrDefault(o => o.Id == x.Id)?.Logo })]);
    });

    private static void CheckStation(Station x)
    {
        if (x.Id is not { Length: > 0 and <= 40 } || x.Name?.Trim() is not { Length: > 0 and <= 24 }) throw new Refused("A name has 1 to 24 characters.");
        if (x.Url != Station.Playlist && (!Uri.TryCreate(x.Url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || x.Url.Length > 500))
            throw new Refused("The stream address must start with https:// or http://.");
        if (!Colour().IsMatch(x.Color ?? "")) throw new Refused("A station has an unknown colour.");
    }

    /// <summary>With these stations only. Blocks of the others go too.</summary>
    private static RadioState Only(RadioState s, Station[] stations)
    {
        var known = stations.Select(x => x.Id).ToHashSet();
        return s with
        {
            Stations = stations,
            Slots = [.. s.Slots.Where(x => known.Contains(x.StationId))],
            Picked = s.Picked is { } p && known.Contains(p) ? p : null,
            PlanVersion = s.PlanVersion + 1,
        };
    }

    /// <summary>Sets the logo of a station, or removes it.</summary>
    public Station SetLogo(string id, byte[]? picture)
    {
        Station? station = null;
        Change(s =>
        {
            station = s.Stations.FirstOrDefault(x => x.Id == id) ?? throw new Refused("This station no longer exists.", 404);
            using var d = db.CreateDbContext();
            d.Logos.Where(l => l.Id == id).ExecuteDelete();
            if (picture is not null)
            {
                d.Logos.Add(new Logo { Id = id, Bytes = picture, Type = Pictures.TypeOf(picture) ?? throw new Refused("This is not a picture that works here. Use PNG, JPEG or WebP.") });
                d.SaveChanges();
            }
            var logo = picture is null ? null : Convert.ToHexString(SHA256.HashData(picture))[..12];
            return s with { Stations = [.. s.Stations.Select(x => x.Id == id ? x with { Logo = logo } : x)] };
        });
        return station!;
    }

    public Logo? Logo(string id)
    {
        using var d = db.CreateDbContext();
        return d.Logos.AsNoTracking().FirstOrDefault(l => l.Id == id);
    }

    private static void CheckVersion(RadioState s, long version)
    {
        if (version != s.PlanVersion) throw new Refused("Someone else just changed this. You now see the newest version. Make your change again.", 409);
    }

    private static void CheckGains(float[] gains)
    {
        if (gains is not { Length: 10 } || !gains.All(g => Math.Abs(g) <= 12)) throw new Refused("The equaliser needs ten values from -12 to 12.");
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex Colour();
}
