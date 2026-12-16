using Microsoft.EntityFrameworkCore;

namespace BingBong.Api;

/// <summary>What a user may do. Everyone may listen and look, also without an account.</summary>
[Flags]
public enum Permission
{
    None = 0,
    /// <summary>Pause, next song, choose a station while the plan is off.</summary>
    Music = 1,
    /// <summary>Equaliser and presets.</summary>
    Sound = 2,
    /// <summary>Week plan, alarms and stations.</summary>
    Plan = 4,
    /// <summary>Accounts, permissions and the activity log.</summary>
    Users = 8,
    /// <summary>Upload and delete music and sound effects, make playlists.</summary>
    Library = 16,
    /// <summary>Play a sound effect now.</summary>
    Effects = 32,
    /// <summary>The volume for everyone, and nothing else.</summary>
    Volume = 64,
    /// <summary>Talk to everyone over the intercom.</summary>
    Intercom = 128,
    /// <summary>Let a voice read a typed text to everyone.</summary>
    Announce = 256,
    All = Music | Sound | Plan | Users | Library | Effects | Volume | Intercom | Announce,
}

public sealed class User
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string PasswordHash { get; set; } = "";
    public Permission Permissions { get; set; }
    public bool Blocked { get; set; }
    /// <summary>Changes with the password or a block, which ends every open session.</summary>
    public string Stamp { get; set; } = NewStamp();
    public static string NewStamp() => Guid.NewGuid().ToString("N");
}

public sealed class Activity
{
    public long Id { get; set; }
    /// <summary>Unix time in milliseconds. SQLite cannot sort a DateTimeOffset.</summary>
    public long At { get; set; }
    public required string Who { get; set; }
    public required string Kind { get; set; }
    public required string What { get; set; }
}

// ponytail: the whole radio state is one JSON value. Give blocks and stations their own tables if they need queries.
public sealed class Setting
{
    public required string Id { get; set; }
    public required string Value { get; set; }
}

/// <summary>A picture that someone uploaded for a station.</summary>
public sealed class Logo
{
    public required string Id { get; set; }
    public required string Type { get; set; }
    public required byte[] Bytes { get; set; }
}

/// <summary>An uploaded song or sound effect. The file itself is in the library folder, with the id as its name.</summary>
public sealed class Sound
{
    public required string Id { get; set; }
    public bool Effect { get; set; }
    public required string Title { get; set; }
    public string? Artist { get; set; }
    public double Seconds { get; set; }
    /// <summary>In dB. Makes every song equally loud.</summary>
    public double Gain { get; set; }
    public long Bytes { get; set; }
    public long At { get; set; }
    public required string By { get; set; }
}

public sealed class Playlist
{
    public required string Id { get; set; }
    public bool Shuffle { get; set; }
    public List<string> Tracks { get; set; } = [];
}

public sealed class Db(DbContextOptions<Db> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Activity> Activity => Set<Activity>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<Logo> Logos => Set<Logo>();
    public DbSet<Sound> Sounds => Set<Sound>();
    public DbSet<Playlist> Playlists => Set<Playlist>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>().Property(u => u.Name).UseCollation("NOCASE").HasMaxLength(40);
        model.Entity<User>().HasIndex(u => u.Name).IsUnique();
        model.Entity<Activity>().HasIndex(a => a.At);
    }
}
