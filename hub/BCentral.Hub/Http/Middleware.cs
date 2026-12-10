using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Peers;

namespace BCentral.Hub.Http;

// The headers on every response (docs/security.md; the task): a strict CSP because the app holds
// the device's signing key, HSTS when the request came over HTTPS, nosniff, no referrer, no
// camera / microphone / geolocation. connect-src names the paired hubs for client failover.
public static class SecurityHeaders
{
    public static void Use(WebApplication app, PeerDirectory peers)
    {
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
                headers["Content-Security-Policy"] = Csp(peers.Origins());
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                if (context.Request.IsHttps)
                {
                    headers["Strict-Transport-Security"] = "max-age=" + Limits.HstsMaxAgeSeconds.ToString(CultureInfo.InvariantCulture);
                }
                return Task.CompletedTask;
            });
            await next(context);
        });
    }

    public static string Csp(IEnumerable<string> peerOrigins)
    {
        var connect = string.Join(' ', new[] { "'self'" }.Concat(peerOrigins.OrderBy(o => o, StringComparer.Ordinal)));
        return "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; "
            + "connect-src " + connect + "; manifest-src 'self'; worker-src 'self'; "
            + "frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";
    }
}

// A write that did not get its turn at the store (P5-26, StoreBusyException) is 503
// store_unavailable with Retry-After, whichever route it was in and however deep — the session's
// slide, the push's import, an audit row, an event. Never a 500: the refused write stored
// nothing, and the client sends the request again. What the request had put on the response (a
// cookie, a status) is taken off first. An answer that has begun (the event stream) cannot be
// changed; the exception goes on and the connection closes.
public static class StoreBusy
{
    public static void Use(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (Core.Store.StoreBusyException busy) when (!context.Response.HasStarted)
            {
                app.Logger.LogWarning("{Method} {Path}: {Reason}; answered 503 store_unavailable", context.Request.Method, context.Request.Path.Value, busy.Message);
                context.Response.Clear();
                await Errors.StoreUnavailable().ExecuteAsync(context);
            }
        });
    }
}

// Before any route: the CSRF header on every state-changing request, the body limits, and the
// per-IP request rate. Runs before routing so static files and 404s are covered too.
public static class RequestGuard
{
    private static readonly string[] AuthPaths = ["/auth/challenge", "/auth/login", "/auth/enroll"];

    public static void Use(WebApplication app, RateLimits limits, TimeProvider clock)
    {
        app.Use(async (context, next) =>
        {
            var method = context.Request.Method;
            var path = context.Request.Path.Value ?? "/";
            if (path == "/index.html")
            {
                // The app's entry is served by the fallback, with the mode tag.
                context.Request.Path = "/";
                path = "/";
            }

            var ip = Audit.ClientIp(context);
            var now = clock.GetUtcNow();
            var isAuth = AuthPaths.Contains(path, StringComparer.Ordinal);
            var limit = isAuth ? Limits.AuthRequestsPerIp : Limits.RequestsPerIp;
            var key = (isAuth ? "auth-ip:" : "ip:") + ip;
            if (limits.Hit(key, Limits.RateWindow, now) > limit)
            {
                await Errors.TooMany(ErrorCodes.RateLimited, "Too many requests from this address.", limits.RetryAfterSeconds(key, Limits.RateWindow, now)).ExecuteAsync(context);
                return;
            }

            if (method is "POST" or "PUT" or "DELETE" or "PATCH")
            {
                if (context.Request.Headers[ContractRouteExtensions.CsrfHeader] != "1")
                {
                    await Errors.Forbidden(ErrorCodes.CsrfHeaderMissing, "The X-BCentral-Request: 1 header is required on every state-changing request.").ExecuteAsync(context);
                    return;
                }
                var max = path == "/sync/entries" ? Limits.EntriesBodyBytes : Limits.DefaultBodyBytes;
                if (context.Request.ContentLength is { } length && length > max)
                {
                    await Errors.TooLarge(max).ExecuteAsync(context);
                    return;
                }
                context.Items[BodyLimitKey] = max;
            }
            await next(context);
        });
    }

    public const string BodyLimitKey = "bcentral.bodyLimit";
}

// The routes a box serves in setup mode (sync-protocol.md, "Box lifecycle"); everything else is
// 503 setup_mode. The PWA's service worker and manifest are not served either.
public static class SetupGate
{
    private static readonly string[] Prefixes = ["/auth/", "/box/", "/.well-known/"];
    private static readonly string[] Exact = ["/healthz", "/version", "/peers/pair", "/openapi.json", "/"];
    private static readonly string[] NotInSetup = ["/sw.js", "/manifest.webmanifest", "/registerSW.js"];

    public static void Use(WebApplication app, HubOptions options)
    {
        if (!options.IsSetup)
        {
            return;
        }
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "/";
            if (NotInSetup.Contains(path, StringComparer.Ordinal) || path.StartsWith("/workbox-", StringComparison.Ordinal))
            {
                await Errors.NotFound().ExecuteAsync(context);
                return;
            }
            var allowed = Exact.Contains(path, StringComparer.Ordinal)
                || Prefixes.Any(p => path.StartsWith(p, StringComparison.Ordinal))
                || path.StartsWith("/assets/", StringComparison.Ordinal)
                || IsPortalAsset(path);
            if (!allowed)
            {
                await Errors.SetupMode().ExecuteAsync(context);
                return;
            }
            await next(context);
        });
    }

    // The build's top-level files the portal page needs (icons).
    private static bool IsPortalAsset(string path)
    {
        return path.EndsWith(".svg", StringComparison.Ordinal) || path.EndsWith(".png", StringComparison.Ordinal) || path.EndsWith(".ico", StringComparison.Ordinal);
    }
}

// Request bodies: read whole within the route's limit (413 past it), parsed with a depth of 32.
public static class Bodies
{
    public sealed record Read(JsonNode? Node, IResult? Error);

    // `optional`: a route whose body may be left out (POST /auth/invitations) reads an empty
    // one as no node and no error.
    public static async Task<Read> Json(HttpContext context, bool optional = false)
    {
        var max = context.Items.TryGetValue(RequestGuard.BodyLimitKey, out var limit) && limit is int value ? value : Limits.DefaultBodyBytes;
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted);
            if (read == 0)
            {
                break;
            }
            if (buffer.Length + read > max)
            {
                return new Read(null, Errors.TooLarge(max));
            }
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0)
        {
            return new Read(null, optional ? null : Errors.InvalidBody("", "A JSON body is required."));
        }
        try
        {
            var node = JsonNode.Parse(buffer.ToArray(), null, new JsonDocumentOptions { MaxDepth = Limits.JsonDepth });
            return new Read(node, null);
        }
        catch (JsonException error)
        {
            return new Read(null, Errors.InvalidBody("", "The body is not JSON: " + error.Message));
        }
    }

    // The body as an object with the contract's shape (short reference), or the 400.
    public static async Task<(JsonObject? Body, IResult? Error)> Shaped(HttpContext context, string reference)
    {
        var read = await Json(context);
        if (read.Error is not null)
        {
            return (null, read.Error);
        }
        var contract = context.RequestServices.GetRequiredService<Contract.OpenApiContract>();
        var failure = contract.Check(reference, read.Node);
        if (failure is not null)
        {
            return (null, Errors.InvalidBody(failure.Pointer, failure.Message));
        }
        return ((JsonObject)read.Node!, null);
    }
}

// Query parameters as the contract types them; a bad one is 400 invalid_body with the parameter's
// name as the pointer.
public static class Params
{
    public static (int Value, IResult? Error) Limit(HttpContext context)
    {
        var text = context.Request.Query["limit"].FirstOrDefault();
        if (text is null)
        {
            return (Limits.DefaultPageSize, null);
        }
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
        {
            return (0, Errors.InvalidBody("/limit", "limit must be an integer from 1 to 1000."));
        }
        return (Math.Min(value, Limits.MaxPageSize), null);
    }

    public static (long Value, IResult? Error) NonNegative(HttpContext context, string name, bool required)
    {
        var text = context.Request.Query[name].FirstOrDefault();
        if (text is null)
        {
            return required ? (0, Errors.InvalidBody("/" + name, $"{name} is required.")) : (0, null);
        }
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return (0, Errors.InvalidBody("/" + name, $"{name} must be a non-negative integer."));
        }
        return (value, null);
    }

    public static (string? Value, IResult? Error) Ulid(HttpContext context, string name, bool required)
    {
        var text = context.Request.Query[name].FirstOrDefault();
        if (text is null)
        {
            return required ? (null, Errors.InvalidBody("/" + name, $"{name} is required.")) : (null, null);
        }
        if (!Core.Journal.Ulids.IsValid(text))
        {
            return (null, Errors.InvalidBody("/" + name, $"{name} must be a ULID."));
        }
        return (text, null);
    }

    public static (string? Value, IResult? Error) DateTime(HttpContext context, string name)
    {
        var text = context.Request.Query[name].FirstOrDefault();
        if (text is null)
        {
            return (null, null);
        }
        if (!Core.Journal.Timestamps.TryParse(text, out _))
        {
            return (null, Errors.InvalidBody("/" + name, $"{name} must be an RFC 3339 date-time."));
        }
        return (text, null);
    }

    public static (string? Value, IResult? Error) Cursor(HttpContext context)
    {
        var text = context.Request.Query["next"].FirstOrDefault();
        if (text is null)
        {
            return (null, null);
        }
        if (text.Length > 200)
        {
            return (null, Errors.InvalidBody("/next", "next is not a cursor this hub issued."));
        }
        return (text, null);
    }
}
