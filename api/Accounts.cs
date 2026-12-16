using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BingBong.Api;

public sealed record UserView(int Id, string Name, string[] Permissions, bool Blocked)
{
    private static readonly Permission[] Each = [Permission.Music, Permission.Volume, Permission.Sound, Permission.Plan, Permission.Library, Permission.Effects, Permission.Intercom, Permission.Announce, Permission.Users];
    public static UserView Of(User u) => new(u.Id, u.Name, Names(u.Permissions), u.Blocked);
    public static string[] Names(Permission p) => [.. Each.Where(x => p.HasFlag(x)).Select(Label)];
    public static Permission Parse(string[]? names) => (names ?? []).Aggregate(Permission.None, (sum, n) =>
        sum | (Each.FirstOrDefault(x => Label(x) == n) is not Permission.None and var p ? p : throw new Refused("Unknown permission.")));
    private static string Label(Permission p) => p.ToString().ToLowerInvariant();
}

/// <summary>Accounts. The last user manager cannot be removed, so nobody can lock everyone out.</summary>
public sealed class Accounts(IDbContextFactory<Db> db, TimeProvider clock)
{
    private const int Tries = 5;
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(1);
    private static readonly PasswordHasher<User> Hasher = new();
    private static readonly User Nobody = new() { Name = "", PasswordHash = Hasher.HashPassword(new User { Name = "" }, User.NewStamp()) };
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Last)> _wrong = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public bool NeedsSetup
    {
        get
        {
            using var d = db.CreateDbContext();
            return !d.Users.Any();
        }
    }

    public User? Find(int id, string stamp)
    {
        using var d = db.CreateDbContext();
        return d.Users.AsNoTracking().FirstOrDefault(u => u.Id == id && u.Stamp == stamp && !u.Blocked);
    }

    /// <summary>First-time setup. Works once: as soon as an account exists it is closed for good.</summary>
    public User Setup(string name, string password)
    {
        lock (_gate)
        {
            if (!NeedsSetup) throw new Refused("Setup is already done. Sign in instead.", 409);
            return Add(name, password, Permission.All);
        }
    }

    public User Create(string name, string password, Permission permissions)
    {
        lock (_gate) return Add(name, password, permissions);
    }

    private User Add(string name, string password, Permission permissions)
    {
        name = name?.Trim() ?? "";
        if (name.Length is < 1 or > 40) throw new Refused("A name has 1 to 40 characters.");
        using var d = db.CreateDbContext();
        if (d.Users.Any(u => u.Name == name)) throw new Refused($"There is already an account with the name {name}.", 409);
        var user = new User { Name = name, Permissions = permissions };
        SetPassword(user, password);
        d.Users.Add(user);
        d.SaveChanges();
        return user;
    }

    private static void SetPassword(User user, string password)
    {
        if (password is not { Length: >= 8 and <= 200 }) throw new Refused("A password has at least 8 characters.");
        user.PasswordHash = Hasher.HashPassword(user, password);
        user.Stamp = User.NewStamp();
    }

    /// <summary>
    /// Waiting is per name, not per address: behind Docker Desktop every visitor has the same address.
    /// The cost is that someone can make a colleague wait, for one minute at a time.
    /// </summary>
    public User SignIn(string name, string password)
    {
        name = name?.Trim() ?? "";
        if (name.Length > 40) name = name[..40];
        var now = clock.GetUtcNow();
        if (_wrong.Count > 1000) _wrong.Clear();
        if (_wrong.TryGetValue(name, out var w))
        {
            if (now - w.Last >= Wait) _wrong.TryRemove(name, out _);
            else if (w.Count >= Tries) throw new Refused("Too many wrong passwords. Wait one minute and try again.", 429);
        }
        // Counted before the check, so many tries at the same moment count too.
        _wrong.AddOrUpdate(name, (1, now), (_, x) => (x.Count + 1, now));

        using var d = db.CreateDbContext();
        var user = d.Users.FirstOrDefault(u => u.Name == name);
        // Unknown names cost the same time, so the answer does not tell which names exist.
        var check = Hasher.VerifyHashedPassword(user ?? Nobody, (user ?? Nobody).PasswordHash, password ?? "");
        if (user is null || check == PasswordVerificationResult.Failed) throw new Refused("The name or password is wrong.", 401);
        _wrong.TryRemove(name, out _);
        return user.Blocked ? throw new Refused("This account is blocked. Ask a user manager.", 403) : user;
    }

    public User ChangeOwnPassword(User me, string current, string next)
    {
        SignIn(me.Name, current);
        return ResetPassword(me.Id, next);
    }

    public UserView[] All()
    {
        using var d = db.CreateDbContext();
        return [.. d.Users.AsNoTracking().OrderBy(u => u.Name).AsEnumerable().Select(UserView.Of)];
    }

    public User Update(int id, Permission permissions, bool blocked) => Update(id, u =>
    {
        if (blocked && !u.Blocked) u.Stamp = User.NewStamp();
        u.Permissions = permissions;
        u.Blocked = blocked;
    });

    public User ResetPassword(int id, string password) => Update(id, u => SetPassword(u, password));

    public User Delete(int id) => Update(id, null);

    private User Update(int id, Action<User>? change)
    {
        lock (_gate)
        {
            using var d = db.CreateDbContext();
            var all = d.Users.ToList();
            var user = all.Find(u => u.Id == id) ?? throw new Refused("This account no longer exists.", 404);
            if (change is null)
            {
                all.Remove(user);
                d.Users.Remove(user);
            }
            else change(user);
            if (!all.Any(u => !u.Blocked && u.Permissions.HasFlag(Permission.Users))) throw new Refused("At least one person must be able to manage users.", 409);
            d.SaveChanges();
            return user;
        }
    }

    public static Task Remember(HttpContext http, User user) => http.SignInAsync(
        new ClaimsPrincipal(new ClaimsIdentity([new("id", $"{user.Id}"), new("stamp", user.Stamp)], CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = true });
}

/// <summary>Who did what. Dragging a control gives one line a minute, not hundreds.</summary>
public sealed class ActivityLog(IDbContextFactory<Db> db, TimeProvider clock)
{
    private const long Merge = 60_000;
    private const long Keep = 90L * 24 * 3600 * 1000;
    private readonly Lock _gate = new();

    public void Write(User who, string kind, string what)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        lock (_gate)
        {
            using var d = db.CreateDbContext();
            var last = d.Activity.OrderByDescending(a => a.Id).FirstOrDefault();
            if (kind is "volume" or "eq" && last?.Who == who.Name && last.Kind == kind && now - last.At < Merge) last.What = what;
            else
            {
                d.Activity.Add(new Activity { At = now, Who = who.Name, Kind = kind, What = what });
                d.Activity.Where(a => a.At < now - Keep).ExecuteDelete();
            }
            d.SaveChanges();
        }
    }

    public object[] Latest()
    {
        using var d = db.CreateDbContext();
        return [.. d.Activity.AsNoTracking().OrderByDescending(a => a.Id).Take(200).Select(a => new { a.Id, a.At, a.Who, a.What })];
    }
}
