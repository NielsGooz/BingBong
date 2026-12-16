using BingBong.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddJsonConsole();
// Event streams never end by themselves, so a restart must not wait for them.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));

var data = builder.Configuration["DATA"] ?? "/data";
Directory.CreateDirectory(data);
builder.Services.AddDbContextFactory<Db>(o => o.UseSqlite($"Data Source={Path.Combine(data, "bingbong.db")}"));
// The keys that sign the session cookies. Without them on disk everyone is signed out at every restart.
builder.Services.AddDataProtection().SetApplicationName("bingbong").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(data, "keys")));
builder.Services.AddSignalR();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Library>().AddSingleton<Radio>().AddSingleton<Accounts>().AddSingleton<ActivityLog>().AddSingleton<Latest>();
builder.Services.AddHttpClient("engine", c =>
{
    c.BaseAddress = new Uri(builder.Configuration["ENGINE"] ?? "http://engine:8080");
    c.Timeout = Timeout.InfiniteTimeSpan; // The event stream never ends.
});
builder.Services.AddHttpClient("covers");
builder.Services.AddSingleton<Covers>().AddSingleton<NowPlaying>().AddHostedService(s => s.GetRequiredService<NowPlaying>());
builder.Services.AddHostedService<EngineRelay>().AddHostedService<EngineOrders>().AddHostedService<Broadcast>();
builder.Services.AddHttpClient("tts", c => c.BaseAddress = new Uri(builder.Configuration["TTS"] ?? "http://tts:8080"));
builder.Services.AddSingleton<Talker>();
builder.Services.AddSingleton<Announcer>().AddHostedService(s => s.GetRequiredService<Announcer>());
builder.Services.AddSingleton<Ringer>().AddHostedService(s => s.GetRequiredService<Ringer>());
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "__Host-bingbong";
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
    // Every request looks the account up again, so a block or a lost permission counts at once.
    o.Events.OnValidatePrincipal = async c =>
    {
        var user = int.TryParse(c.Principal?.FindFirst("id")?.Value, out var id)
            ? c.HttpContext.RequestServices.GetRequiredService<Accounts>().Find(id, c.Principal!.FindFirst("stamp")?.Value ?? "")
            : null;
        c.HttpContext.Items["user"] = user;
        if (user is not null) return;
        c.RejectPrincipal();
        await c.HttpContext.SignOutAsync();
    };
});

var app = builder.Build();
using (var db = app.Services.GetRequiredService<IDbContextFactory<Db>>().CreateDbContext())
{
    db.Database.Migrate();
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL");
}
app.Services.GetRequiredService<Library>().Load();
app.Services.GetRequiredService<Radio>().Load();

app.Use(async (http, next) =>
{
    // A second lock besides SameSite cookies: other websites cannot send commands.
    if (!HttpMethods.IsGet(http.Request.Method) && http.Request.Path.StartsWithSegments("/api")
        && http.Request.Headers["Sec-Fetch-Site"].ToString() is not ("" or "same-origin"))
    {
        http.Response.StatusCode = 403;
        return;
    }
    try
    {
        await next();
    }
    catch (Refused e)
    {
        http.Response.StatusCode = e.Status;
        await http.Response.WriteAsJsonAsync(new { error = e.Message });
    }
});
app.UseAuthentication();
app.UseWebSockets();

var api = app.MapGroup("/api");
api.MapGet("/health", (Latest latest) => latest.Engine is { } e ? Results.Ok(e) : Results.Json(new { engine = "unreachable" }, statusCode: 503));

// Pictures are for everyone who listens. The address changes with the picture, so browsers may keep it.
api.MapGet("/covers/{id}", (string id, HttpContext http, Covers covers) => covers.Get(id) is { } p ? Picture(http, p.Type, p.Bytes) : Results.NotFound());
api.MapGet("/logos/{id}", (string id, HttpContext http, Radio radio) => radio.Logo(id) is { } p ? Picture(http, p.Type, p.Bytes) : Results.NotFound());

// ---------------------------------------------------------------- session

api.MapGet("/session", (HttpContext http, Accounts accounts) =>
    new { setup = accounts.NeedsSetup, user = Me(http) is { } me ? UserView.Of(me) : null });
api.MapPost("/setup", async (Credentials c, HttpContext http, Accounts accounts, ActivityLog log, IHubContext<RadioHub> hub) =>
{
    var user = accounts.Setup(c.Name, c.Password);
    log.Write(user, "account", "set up BingBong");
    await Accounts.Remember(http, user);
    await hub.Clients.All.SendAsync("session");
});
api.MapPost("/login", (Credentials c, HttpContext http, Accounts accounts) => Accounts.Remember(http, accounts.SignIn(c.Name, c.Password)));
api.MapPost("/logout", (HttpContext http) => http.SignOutAsync());
api.MapPut("/password", (PasswordChange c, HttpContext http, Accounts accounts) =>
    Accounts.Remember(http, accounts.ChangeOwnPassword(Me(http)!, c.Current, c.Next))).AddEndpointFilter(Needs(Permission.None));

// ---------------------------------------------------------------- music and sound

var music = api.MapGroup("/radio").AddEndpointFilter(Needs(Permission.Music)).AddEndpointFilter(AnswerWithView);
music.MapPut("/paused", (PausedBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.Pause(b.Paused);
    log.Write(Me(http)!, "pause", b.Paused ? "paused the music" : "resumed the music");
});
music.MapPut("/station", (StationBody b, HttpContext http, Radio radio, ActivityLog log) =>
    log.Write(Me(http)!, "station", $"chose {radio.Tune(b.Id).Name}"));
music.MapPost("/skip", (HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.Skip();
    log.Write(Me(http)!, "skip", "skipped a song");
});

api.MapPut("/radio/volume", (VolumeBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.SetVolume(b.Volume);
    log.Write(Me(http)!, "volume", $"set the volume to {Math.Round(b.Volume * 100)}");
}).AddEndpointFilter(Needs(Permission.Volume)).AddEndpointFilter(AnswerWithView);

var sound = api.MapGroup("/radio").AddEndpointFilter(Needs(Permission.Sound)).AddEndpointFilter(AnswerWithView);
sound.MapPut("/eq", (EqBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.SetEq(b.Gains);
    log.Write(Me(http)!, "eq", "changed the equaliser");
});
sound.MapPut("/presets/{name}", (string name, EqBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.SavePreset(name, b.Gains);
    log.Write(Me(http)!, "preset", $"saved the preset {name}");
});
sound.MapDelete("/presets/{name}", (string name, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.DeletePreset(name);
    log.Write(Me(http)!, "preset", $"deleted the preset {name}");
});

// ---------------------------------------------------------------- week plan and stations

var plan = api.MapGroup("/radio").AddEndpointFilter(Needs(Permission.Plan)).AddEndpointFilter(AnswerWithView);
plan.MapPut("/plan", (PlanBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.SwitchPlan(b.On);
    log.Write(Me(http)!, "plan", b.On ? "switched the week plan on" : "switched the week plan off");
});
plan.MapPut("/slots", (SlotsBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.SetSlots(b.Slots, b.Version);
    log.Write(Me(http)!, "plan", "changed the week plan");
});
plan.MapPut("/alarms", (AlarmsBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    radio.SetAlarms(b.Alarms, b.Version);
    log.Write(Me(http)!, "alarms", "changed the alarms");
});
plan.MapPut("/stations", (StationsBody b, HttpContext http, Radio radio, ActivityLog log) =>
{
    var before = radio.View.Radio.Stations;
    radio.SetStations(b.Stations, b.Version);
    var added = b.Stations.ExceptBy(before.Select(s => s.Id), s => s.Id).Select(s => $"added {s.Name}");
    var removed = before.ExceptBy(b.Stations.Select(s => s.Id), s => s.Id).Select(s => $"removed {s.Name}");
    log.Write(Me(http)!, "stations", string.Join(", ", added.Concat(removed)) is { Length: > 0 } text ? text : "changed the stations");
});
plan.MapPut("/stations/{id}/logo", async (string id, HttpContext http, Radio radio, ActivityLog log) =>
{
    const int most = 500_000;
    if (http.Request.ContentLength is not (> 0 and <= most)) throw new Refused("A logo can be 500 kB at most.", 413);
    var bytes = new byte[http.Request.ContentLength.Value];
    await http.Request.Body.ReadExactlyAsync(bytes, http.RequestAborted);
    log.Write(Me(http)!, "stations", $"changed the logo of {radio.SetLogo(id, bytes).Name}");
});
plan.MapDelete("/stations/{id}/logo", (string id, HttpContext http, Radio radio, ActivityLog log) =>
    log.Write(Me(http)!, "stations", $"removed the logo of {radio.SetLogo(id, null).Name}"));
api.MapPost("/stations/test", async (TestBody b, IHttpClientFactory http, CancellationToken stop) =>
{
    using var answer = await http.CreateClient("engine").PostAsJsonAsync("/probe", new { url = b.Url }, stop);
    return answer.IsSuccessStatusCode ? Results.Content(await answer.Content.ReadAsStringAsync(stop), "application/json") : Results.Ok(new { result = "failed" });
}).AddEndpointFilter(Needs(Permission.Plan));

// ---------------------------------------------------------------- sound effects and own music

var effects = api.MapGroup("/effects").AddEndpointFilter(Needs(Permission.Effects));
effects.MapPost("/{id}", (string id, HttpContext http, Ringer ringer) => ringer.Play(Me(http)!, id));
effects.MapDelete("/", (Ringer ringer) => ringer.Stop());

api.MapGet("/talk", (int rate, int shittiness, HttpContext http, Talker talker) => talker.Talk(http, Me(http)!, rate, shittiness)).AddEndpointFilter(Needs(Permission.Intercom));
var announce = api.MapGroup("/announcements").AddEndpointFilter(Needs(Permission.Announce));
announce.MapPost("/", (AnnounceBody b, HttpContext http, Announcer announcer) => announcer.Add(Me(http)!, b.Text, b.Voice, b.Shittiness));
announce.MapDelete("/{id}", (string id, HttpContext http, Announcer announcer) => announcer.Remove(Me(http)!, id));

api.MapGet("/library", (Library library) => library.View).AddEndpointFilter(Needs(Permission.None));
var files = api.MapGroup("/library").AddEndpointFilter(Needs(Permission.Library)).AddEndpointFilter(AnswerWithLibrary);
files.MapPost("/", async (string name, bool effect, HttpContext http, Library library, ActivityLog log) =>
{
    if (http.Request.ContentLength is not { } length || length == 0) throw new Refused("There is nothing in this file.");
    if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = Library.MostBytes;
    var sound = await library.Add(http.Request.Body, length, name, effect, Me(http)!, http.RequestAborted);
    log.Write(Me(http)!, "library", $"uploaded {sound.Title}");
});
files.MapDelete("/{id}", (string id, HttpContext http, Library library, Radio radio, ActivityLog log) =>
{
    if (radio.View.Radio.Alarms.Any(a => a.EffectId == id)) throw new Refused("An alarm uses this sound. Change that alarm first.", 409);
    log.Write(Me(http)!, "library", $"deleted {library.Delete(id).Title}");
});
files.MapPut("/playlists/{id}", (string id, PlaylistBody b, HttpContext http, Library library, Radio radio, ActivityLog log) =>
{
    // First the dial, because that checks the name. A playlist without songs is silent.
    radio.SetPlaylist(id, b.Name, b.Color);
    library.SavePlaylist(id, b.Shuffle, b.Tracks);
    log.Write(Me(http)!, "playlist", $"changed the playlist {b.Name.Trim()}");
});
files.MapDelete("/playlists/{id}", (string id, HttpContext http, Library library, Radio radio, ActivityLog log) =>
{
    var name = radio.RemovePlaylist(id);
    library.DeletePlaylist(id);
    log.Write(Me(http)!, "playlist", $"deleted the playlist {name}");
});

// ---------------------------------------------------------------- users

var users = api.MapGroup("/users").AddEndpointFilter(Needs(Permission.Users));
users.MapGet("/", (Accounts accounts) => accounts.All());
users.MapPost("/", (NewUser b, HttpContext http, Accounts accounts, ActivityLog log) =>
{
    var user = accounts.Create(b.Name, b.Password, UserView.Parse(b.Permissions));
    log.Write(Me(http)!, "account", $"made an account for {user.Name}");
    return UserView.Of(user);
});
users.MapPut("/{id:int}", async (int id, UserChange b, HttpContext http, Accounts accounts, ActivityLog log, IHubContext<RadioHub> hub) =>
{
    var user = accounts.Update(id, UserView.Parse(b.Permissions), b.Blocked);
    var may = UserView.Names(user.Permissions);
    log.Write(Me(http)!, "account", user.Blocked ? $"blocked {user.Name}" : $"set the permissions of {user.Name}: {(may.Length == 0 ? "none" : string.Join(", ", may))}");
    await hub.Clients.All.SendAsync("session");
    return UserView.Of(user);
});
users.MapPut("/{id:int}/password", async (int id, ResetBody b, HttpContext http, Accounts accounts, ActivityLog log, IHubContext<RadioHub> hub) =>
{
    var user = accounts.ResetPassword(id, b.Password);
    log.Write(Me(http)!, "account", $"set a new password for {user.Name}");
    if (user.Id == Me(http)!.Id) await Accounts.Remember(http, user);
    await hub.Clients.All.SendAsync("session");
});
users.MapDelete("/{id:int}", async (int id, HttpContext http, Accounts accounts, ActivityLog log, IHubContext<RadioHub> hub) =>
{
    log.Write(Me(http)!, "account", $"deleted the account of {accounts.Delete(id).Name}");
    await hub.Clients.All.SendAsync("session");
});
api.MapGet("/activity", (ActivityLog log) => log.Latest()).AddEndpointFilter(Needs(Permission.Users));

app.MapHub<RadioHub>("/hub");
app.Run();

static IResult Picture(HttpContext http, string type, byte[] bytes)
{
    http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    return Results.Bytes(bytes, type);
}

static User? Me(HttpContext http) => http.Items["user"] as User;

// The sender sees the result of a change at once, also when someone else changed something in the same moment.
static async ValueTask<object?> AnswerWithView(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
{
    await next(context);
    return context.HttpContext.RequestServices.GetRequiredService<Radio>().View;
}

// Open pages read the library again, and the engine gets the new songs.
static async ValueTask<object?> AnswerWithLibrary(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
{
    await next(context);
    var services = context.HttpContext.RequestServices;
    services.GetRequiredService<Radio>().Changed.Writer.TryWrite(true);
    await services.GetRequiredService<IHubContext<RadioHub>>().Clients.All.SendAsync("library");
    return services.GetRequiredService<Library>().View;
}

static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Needs(Permission permission) => (context, next) =>
    Me(context.HttpContext) is not { } me ? throw new Refused("Sign in to change this.", 401)
    : !me.Permissions.HasFlag(permission) ? throw new Refused("Your account may not change this.", 403)
    : next(context);

public sealed record Credentials(string Name, string Password);
public sealed record PasswordChange(string Current, string Next);
public sealed record PausedBody(bool Paused);
public sealed record VolumeBody(float Volume);
public sealed record StationBody(string Id);
public sealed record EqBody(float[] Gains);
public sealed record AnnounceBody(string Text, string Voice, int Shittiness);
public sealed record PlanBody(bool On);
public sealed record SlotsBody(Slot[] Slots, long Version);
public sealed record AlarmsBody(Alarm[] Alarms, long Version);
public sealed record PlaylistBody(string Name, string Color, bool Shuffle, string[] Tracks);
public sealed record StationsBody(Station[] Stations, long Version);
public sealed record TestBody(string Url);
public sealed record NewUser(string Name, string Password, string[]? Permissions);
public sealed record UserChange(string[]? Permissions, bool Blocked);
public sealed record ResetBody(string Password);
public partial class Program;
