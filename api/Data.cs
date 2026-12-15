using Microsoft.EntityFrameworkCore;

namespace BingBong.Api;

/// <summary>What a user may do. Everyone may listen and look, also without an account.</summary>
[Flags]
public enum Permission
{
    None = 0,
    /// <summary>Pause, volume, choose a station while the plan is off.</summary>
    Music = 1,
    /// <summary>Equaliser and presets.</summary>
    Sound = 2,
    /// <summary>Week plan and stations.</summary>
    Plan = 4,
    /// <summary>Accounts, permissions and the activity log.</summary>
    Users = 8,
    All = Music | Sound | Plan | Users,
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

public sealed class Db(DbContextOptions<Db> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Activity> Activity => Set<Activity>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<Logo> Logos => Set<Logo>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>().Property(u => u.Name).UseCollation("NOCASE").HasMaxLength(40);
        model.Entity<User>().HasIndex(u => u.Name).IsUnique();
        model.Entity<Activity>().HasIndex(a => a.At);
    }
}
