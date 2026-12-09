using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Auth;

public static class Roles
{
    public const string Staff = "staff";
    public const string Admin = "admin";
    public const string Hub = "hub";
    // The wizard's session in setup mode: not a device, not a role of the contract's Role enum.
    public const string Setup = "setup";
}

// The caller as the hub sees it on this request: which tenant, which device, which role.
public sealed record Session(
    string AssociationId,
    string DeviceId,
    string Role,
    string DeviceName,
    string Id,
    DateTimeOffset ExpiresAt)
{
    public bool IsSetup => Role == Roles.Setup;
    public bool IsHub => Role == Roles.Hub;
    public bool IsAdmin => Role == Roles.Admin;
    // What staff may do, admin may do too.
    public bool IsStaffOrAdmin => Role is Roles.Staff or Roles.Admin;
}

// Server-side sessions keyed by device, 30 days sliding, carried in the __Host-bcentral cookie
// (Secure, HttpOnly, SameSite=Strict, Path=/). The cookie is "<associationId>.<token>": the
// tenant selects the row, the hash of the token is the row's id, so a copied store logs nobody
// in. Setup sessions (bcentral_setup, plain HTTP on 192.168.4.1) live in memory and die with the
// process — and with the mode switch, which is a restart.
public sealed class Sessions
{
    public const string CookieName = "__Host-bcentral";
    public const string SetupCookieName = "bcentral_setup";

    private readonly SqliteStore store;
    private readonly TimeProvider clock;
    private readonly HubOptions options;
    private readonly HomeAssociation home;
    private readonly Dictionary<string, DateTimeOffset> setupSessions = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public Sessions(SqliteStore store, TimeProvider clock, HubOptions options, HomeAssociation home)
    {
        this.store = store;
        this.clock = clock;
        this.options = options;
        this.home = home;
    }

    // Creates the row and sets the cookie; returns the session.
    public Session Create(HttpContext context, string associationId, JsonObject device)
    {
        var now = clock.GetUtcNow();
        var token = Base64Url.Random(32);
        var id = HashToken(token);
        var expiresAt = now + Limits.SessionLifetime;
        var deviceId = Fields.RequireString(device, "deviceId");
        store.CreateSession(associationId, id, deviceId, now, expiresAt, new JsonObject { ["createdAt"] = Timestamps.Wire(now), ["slidAt"] = Timestamps.Wire(now) });
        context.Response.Cookies.Append(CookieName, associationId + "." + token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = expiresAt,
        });
        return new Session(associationId, deviceId, Fields.RequireString(device, "role"), Fields.RequireString(device, "name"), id, expiresAt);
    }

    public void Clear(HttpContext context)
    {
        context.Response.Cookies.Append(CookieName, "", new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = DateTimeOffset.UnixEpoch,
        });
    }

    public void Delete(Session session)
    {
        if (session.IsSetup)
        {
            lock (gate)
            {
                setupSessions.Remove(session.Id);
            }
            return;
        }
        store.DeleteSession(session.AssociationId, session.Id);
    }

    public Session CreateSetup(HttpContext context)
    {
        var now = clock.GetUtcNow();
        var token = Base64Url.Random(32);
        var expiresAt = now + Limits.SetupSessionLifetime;
        lock (gate)
        {
            setupSessions[token] = expiresAt;
        }
        context.Response.Cookies.Append(SetupCookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = false,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = expiresAt,
        });
        return new Session(home.AssociationId, "", Roles.Setup, "setup", token, expiresAt);
    }

    // The session of this request, or why there is none. The result is cached on the request.
    public Resolution Resolve(HttpContext context)
    {
        if (context.Items.TryGetValue(typeof(Resolution), out var cached) && cached is Resolution resolution)
        {
            return resolution;
        }
        resolution = ResolveUncached(context);
        context.Items[typeof(Resolution)] = resolution;
        return resolution;
    }

    // The device cookie first; in setup mode the setup cookie is read whenever the device cookie
    // does not resolve to a live session — absent, unknown, expired or revoked (P4-18, found by
    // P4-10: on a secure-context development origin the wizard may hold both cookies, and the
    // apply's password change ends the device session; the live setup session must still count).
    private Resolution ResolveUncached(HttpContext context)
    {
        var now = clock.GetUtcNow();
        Resolution? device = null;
        if (context.Request.Cookies.TryGetValue(CookieName, out var cookie) && !string.IsNullOrEmpty(cookie))
        {
            device = ResolveDevice(cookie, now);
            if (device.Session is not null)
            {
                return device;
            }
        }
        if (options.IsSetup && context.Request.Cookies.TryGetValue(SetupCookieName, out var setupToken) && !string.IsNullOrEmpty(setupToken))
        {
            lock (gate)
            {
                if (setupSessions.TryGetValue(setupToken, out var expiresAt) && expiresAt > now)
                {
                    return Resolution.Ok(new Session(home.AssociationId, "", Roles.Setup, "setup", setupToken, expiresAt));
                }
                setupSessions.Remove(setupToken);
            }
            return device ?? Resolution.Fail(ErrorCodes.SessionExpired, "The setup session has expired; log in again.");
        }
        return device ?? Resolution.Fail(ErrorCodes.SessionRequired, "Log in.");
    }

    private Resolution ResolveDevice(string cookie, DateTimeOffset now)
    {
        var dot = cookie.IndexOf('.');
        if (dot <= 0 || !Ulids.IsValid(cookie[..dot]))
        {
            return Resolution.Fail(ErrorCodes.SessionRequired, "Log in.");
        }
        // The cookie names the id the session was made under; after an adoption (P5-15) the
        // row is under the id the box took, and the device keeps its session.
        var associationId = home.Current(cookie[..dot]);
        var id = HashToken(cookie[(dot + 1)..]);
        var row = store.Session(associationId, id);
        if (row is null)
        {
            return Resolution.Fail(ErrorCodes.SessionRequired, "Log in.");
        }
        if (row.ExpiresAt <= now)
        {
            store.DeleteSession(associationId, id);
            return Resolution.Fail(ErrorCodes.SessionExpired, "The session has expired; log in again.");
        }
        if (Fields.Boolean(row.Device, "revoked") ?? false)
        {
            store.DeleteSessionsForDevice(associationId, row.DeviceId);
            return Resolution.Fail(ErrorCodes.DeviceRevoked, "This device has been revoked.");
        }
        var expiresAt = row.ExpiresAt;
        var slidAt = Fields.String(row.Session, "slidAt");
        if (slidAt is null || Timestamps.Parse(slidAt) + Limits.SessionSlideEvery <= now)
        {
            // Sliding expiry and last-seen, at most once an hour per session.
            expiresAt = now + Limits.SessionLifetime;
            store.SlideSession(associationId, id, expiresAt);
            store.TouchDevice(associationId, row.DeviceId, now);
        }
        return Resolution.Ok(new Session(
            associationId,
            row.DeviceId,
            Fields.RequireString(row.Device, "role"),
            Fields.RequireString(row.Device, "name"),
            id,
            expiresAt));
    }

    // Re-reads a session the request already resolved: still there, not expired, device not
    // revoked (the event stream asks on every heartbeat).
    public bool StillValid(Session session, DateTimeOffset now)
    {
        if (session.IsSetup)
        {
            lock (gate)
            {
                return setupSessions.TryGetValue(session.Id, out var expiresAt) && expiresAt > now;
            }
        }
        var row = store.Session(session.AssociationId, session.Id);
        return row is not null && row.ExpiresAt > now && !(Fields.Boolean(row.Device, "revoked") ?? false);
    }

    private static string HashToken(string token)
    {
        return Base64Url.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    public sealed record Resolution(Session? Session, string? Code, string? Message)
    {
        public static Resolution Ok(Session session)
        {
            return new Resolution(session, null, null);
        }

        public static Resolution Fail(string code, string message)
        {
            return new Resolution(null, code, message);
        }

        public ErrorResult Unauthorized()
        {
            return Errors.Unauthorized(Code ?? ErrorCodes.SessionRequired, Message ?? "Log in.");
        }
    }
}

// The hub's home association in phase 4 (one per hub): every bootstrap (admin password, setup
// wizard, the CLI's pairing codes) enrols into it. The one place the running hub holds the id
// (P5-15): a box that takes its internet hub's id at pairing calls Adopt after the store's
// transaction, and every component — the sessions, the radio's journal, the peer rounds, the box
// routes — reads the new id on its next use, with no restart. The ids the store left are kept:
// a session cookie names the id it was made under, and Current maps it.
public sealed class HomeAssociation
{
    private readonly object gate = new();
    private string associationId;
    private HashSet<string> former;

    public HomeAssociation(string associationId, IEnumerable<string>? former = null)
    {
        this.associationId = associationId;
        this.former = new HashSet<string>(former ?? [], StringComparer.Ordinal);
    }

    public string AssociationId
    {
        get
        {
            lock (gate)
            {
                return associationId;
            }
        }
    }

    // The id as it reads today: an id this hub had before an adoption is the home association.
    public string Current(string id)
    {
        lock (gate)
        {
            return former.Contains(id) ? associationId : id;
        }
    }

    public void Adopt(string adopted)
    {
        lock (gate)
        {
            var next = new HashSet<string>(former, StringComparer.Ordinal) { associationId };
            next.Remove(adopted);
            former = next;
            associationId = adopted;
        }
    }
}

// A fault injected into the adoption's transaction (P5-15): the tests register one that throws
// at a named step; the hub's own does nothing.
public sealed class AdoptionSteps
{
    public Action<string>? Step { get; set; }
}

// Who may do what, per route. Every handler starts with one of these; the error is the answer.
public static class Guard
{
    // Any device session: staff, admin or hub. Not a setup session.
    public static (Session? Session, IResult? Error) Device(HttpContext context)
    {
        var resolution = context.RequestServices.GetRequiredService<Sessions>().Resolve(context);
        if (resolution.Session is null)
        {
            return (null, resolution.Unauthorized());
        }
        if (resolution.Session.IsSetup)
        {
            return (null, Errors.Unauthorized(ErrorCodes.SessionRequired, "A device session is required here."));
        }
        if (OverDeviceRate(context, resolution.Session) is { } over)
        {
            return (null, over);
        }
        return (resolution.Session, null);
    }

    private const string DeviceRateKey = "bcentral.deviceRate";

    // The per-device request rate (P5-04; sync-protocol.md, "Errors and limits": 429 rate_limited
    // with Retry-After, per device and per IP): Limits.RequestsPerDevice requests of one device
    // session's device in Limits.RateWindow, whatever addresses they come from — the per-IP count
    // (RequestGuard) does not see a device that moves between addresses. Counted once per
    // request, however many guards a handler asks; a setup session is no device and is not
    // counted. Null when the request is within the rate.
    public static IResult? OverDeviceRate(HttpContext context, Session session)
    {
        if (session.IsSetup)
        {
            return null;
        }
        if (context.Items.TryGetValue(DeviceRateKey, out var counted))
        {
            return counted as IResult;
        }
        var limits = context.RequestServices.GetRequiredService<RateLimits>();
        var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        var key = "device:" + session.AssociationId + ":" + session.DeviceId;
        IResult? over = null;
        if (limits.Hit(key, Limits.RateWindow, now) > Limits.RequestsPerDevice)
        {
            over = Errors.TooMany(ErrorCodes.RateLimited, "Too many requests from this device.", limits.RetryAfterSeconds(key, Limits.RateWindow, now));
        }
        context.Items[DeviceRateKey] = over;
        return over;
    }

    public static (Session? Session, IResult? Error) StaffOrAdmin(HttpContext context)
    {
        var (session, error) = Device(context);
        if (error is not null)
        {
            return (null, error);
        }
        if (!session!.IsStaffOrAdmin)
        {
            return (null, Errors.Forbidden(ErrorCodes.StaffRoleRequired, "A staff or admin session is required here."));
        }
        return (session, null);
    }

    public static (Session? Session, IResult? Error) Admin(HttpContext context)
    {
        var (session, error) = Device(context);
        if (error is not null)
        {
            return (null, error);
        }
        if (!session!.IsAdmin)
        {
            return (null, Errors.Forbidden(ErrorCodes.AdminRoleRequired, "An admin session is required here."));
        }
        return (session, null);
    }

    public static (Session? Session, IResult? Error) Hub(HttpContext context)
    {
        var (session, error) = Device(context);
        if (error is not null)
        {
            return (null, error);
        }
        if (!session!.IsHub)
        {
            return (null, Errors.Forbidden(ErrorCodes.HubRoleRequired, "A hub session is required here."));
        }
        return (session, null);
    }

    // An admin session, or the wizard's setup session in setup mode (the pairing and box routes).
    public static (Session? Session, IResult? Error) AdminOrSetup(HttpContext context)
    {
        var resolution = context.RequestServices.GetRequiredService<Sessions>().Resolve(context);
        if (resolution.Session is null)
        {
            return (null, resolution.Unauthorized());
        }
        if (OverDeviceRate(context, resolution.Session) is { } over)
        {
            return (null, over);
        }
        if (resolution.Session.IsSetup || resolution.Session.IsAdmin)
        {
            return (resolution.Session, null);
        }
        return (null, Errors.Forbidden(ErrorCodes.AdminRoleRequired, "An admin session is required here."));
    }
}
