using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// The last report of POST /box/verify-journal (P5-10), kept in memory with the time it was made
// (its `at`): the status page shows it without reading the whole journal again, and a new run
// happens only when someone asks for one. The box's home association's; gone with the process.
public sealed class JournalVerifications
{
    private readonly object gate = new();
    private JsonObject? last;

    public void Keep(JsonObject report)
    {
        lock (gate)
        {
            last = Fields.Clone(report);
        }
    }

    public JsonObject? Last()
    {
        lock (gate)
        {
            return last is null ? null : Fields.Clone(last);
        }
    }
}

// /box/*: the portal's API (sync-api.openapi.yaml, box). The hub never touches the host: it
// writes the desired configuration and request flags into its data directory, and the box agent
// (box/agent) does the rest and answers through files. Every route is 501 not_a_box on an
// internet hub; in setup mode these are the only routes besides auth.
public static class BoxRoutes
{
    private const string PendingStaffHash = "box.pending.staffPasswordHash";
    private const string PendingAdminHash = "box.pending.adminPasswordHash";

    public static void Map(WebApplication app)
    {
        app.MapGet("/box/status", Status)
            .Operation("getBoxStatus", [(200, "BoxStatus"), (401, "Error"), (501, "Error"), (503, "Error")]);
        app.MapGet("/box/presence", GetPresence)
            .Operation("getBoxPresence", [(200, "Presence"), (404, "Error")]);
        app.MapGet("/box/config", GetConfig)
            .Operation("getBoxConfig", [(200, "BoxConfig"), (401, "Error"), (403, "Error"), (404, "Error"), (501, "Error"), (503, "Error")]);
        app.MapPut("/box/config", PutConfig)
            .Operation("putBoxConfig", [(200, "BoxConfig"), (400, "Error"), (401, "Error"), (403, "Error"), (501, "Error"), (503, "Error")], body: "BoxConfig");
        app.MapPost("/box/apply", Apply)
            .Operation("applyBoxConfig", [(200, "ApplyResult"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (501, "Error"), (504, "Error"), (503, "Error")]);
        app.MapPost("/box/certificate/renew", RenewCertificate)
            .Operation("renewBoxCertificate", [(202, "CertBlock"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (501, "Error"), (503, "Error"), (504, "Error")]);
        app.MapPost("/box/reboot", Reboot)
            .Operation("rebootBox", [(202, null), (401, "Error"), (403, "Error"), (501, "Error"), (503, "Error")]);
        app.MapPost("/box/factory-reset", FactoryReset)
            .Operation("factoryResetBox", [(202, null), (400, "Error"), (401, "Error"), (403, "Error"), (501, "Error"), (503, "Error")], body: "FactoryResetRequest");
        app.MapGet("/box/verify-journal", LastVerification)
            .Operation("getJournalVerification", [(200, "JournalVerification"), (401, "Error"), (403, "Error"), (404, "Error"), (501, "Error"), (503, "Error")]);
        app.MapPost("/box/verify-journal", VerifyJournal)
            .Operation("verifyJournal", [(200, "JournalVerification"), (401, "Error"), (403, "Error"), (501, "Error"), (503, "Error")]);
        BoxUpdateRoutes.Map(app);
        BoxBackupRoutes.Map(app);
    }

    // The box belongs to its home association: a session of another tenant (a store that holds two
    // associations) is answered 404 on every box route, as anything cross-tenant is (P4-17; the
    // box.json, the flags and the journal it verifies are the home association's).
    internal static IResult? NotHome(Session session, HomeAssociation home)
    {
        return session.AssociationId == home.AssociationId ? null : Errors.NotFound();
    }

    // The box status page's "Verify journal" (P4-16): every entry of the association checked
    // against the devices the hub holds, the same check `bcentral verify` runs on an export.
    // Staff or admin; it writes nothing to the store. The run reads every entry, so it happens
    // on request only (POST, P5-10) and its report is kept: GET answers the last one with its
    // time (`at`), 404 while none has been made since the hub started.
    private static IResult VerifyJournal(HttpContext context, HubOptions options, HomeAssociation home, SqliteStore store, TimeProvider clock, JournalVerifications verifications)
    {
        if (VerifyGuard(context, options, home) is { } refused)
        {
            return refused;
        }
        var associationId = home.AssociationId;
        var report = JournalVerifier.Verify(store.AllEntries(associationId), store.AllDevices(associationId).Select(row => row.Device)).ToJson(clock.GetUtcNow());
        verifications.Keep(report);
        return Wire.Ok(report);
    }

    private static IResult LastVerification(HttpContext context, HubOptions options, HomeAssociation home, JournalVerifications verifications)
    {
        if (VerifyGuard(context, options, home) is { } refused)
        {
            return refused;
        }
        return verifications.Last() is { } report ? Wire.Ok(report) : Errors.NotFound();
    }

    private static IResult? VerifyGuard(HttpContext context, HubOptions options, HomeAssociation home)
    {
        var (session, error) = Guard.StaffOrAdmin(context);
        if (error is not null)
        {
            return error;
        }
        if (NotHome(session!, home) is { } foreign)
        {
            return foreign;
        }
        return options.IsBox ? null : Errors.NotABox();
    }

    // Staff, admin or the wizard's setup session (the wizard polls presence).
    private static IResult Status(HttpContext context, HubOptions options, HomeAssociation home, BoxStatusReader reader)
    {
        var resolution = context.RequestServices.GetRequiredService<Sessions>().Resolve(context);
        if (resolution.Session is null)
        {
            return resolution.Unauthorized();
        }
        if (Guard.OverDeviceRate(context, resolution.Session) is { } over)
        {
            return over;
        }
        if (!resolution.Session.IsSetup && !resolution.Session.IsStaffOrAdmin)
        {
            return Errors.Forbidden(ErrorCodes.StaffRoleRequired, "A staff, admin or setup session is required here.");
        }
        if (NotHome(resolution.Session, home) is { } foreign)
        {
            return foreign;
        }
        if (!options.IsBox)
        {
            return Errors.NotABox();
        }
        return Wire.Ok(reader.Current());
    }

    // The presence window without a session (P4-18): the wizard's welcome step shows "the button
    // was pressed" before anyone types the setup password. A box in setup mode only — everywhere
    // else 404, so nothing about an operational box or an internet hub is public here. What it
    // tells someone on the setup wifi is that a button was pressed on a box they already hold
    // the setup passphrase of.
    private static IResult GetPresence(HttpContext context, HubOptions options, BoxStatusReader reader)
    {
        if (!options.IsBox || !options.IsSetup)
        {
            return Errors.NotFound();
        }
        // The route is public and polled by a page nobody has logged in on; the agent writes the
        // status every few seconds, so an answer two seconds old is as good as a new one (P5-04).
        context.Response.Headers.CacheControl = PresenceCacheControl;
        var status = reader.Current();
        return Wire.Ok(status["presence"] is JsonObject presence
            ? Fields.Clone(presence)
            : new JsonObject { ["open"] = false, ["until"] = null });
    }

    public const string PresenceCacheControl = "max-age=2";

    private static IResult GetConfig(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files)
    {
        var (session, error) = Guard.AdminOrSetup(context);
        if (error is not null)
        {
            return error;
        }
        if (NotHome(session!, home) is { } foreign)
        {
            return foreign;
        }
        if (!options.IsBox)
        {
            return Errors.NotABox();
        }
        var stored = files.ReadJson(files.Config);
        // Nothing saved yet (a fresh box): 404 not_found, as the contract declares since P4-18 —
        // what the wizard reads as "nothing saved yet".
        return stored is null ? Errors.NotFound() : Wire.Ok(BoxConfigs.Readable(stored));
    }

    // "Renew now" (P4-18): the agent runs P4-11's `box-cert force` for the hub, which can only
    // write a flag; the answer is 202 with the cert block as it stands, because lego takes a
    // minute or more and the outcome arrives in status.json (lastRenewalAt, lastRenewalResult).
    // Admin, a box, operational mode (the wizard's apply issues the first certificate), a saved
    // configuration; one request with the agent at a time.
    private static async Task<IResult> RenewCertificate(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, BoxStatusReader reader, ILogger<BoxFiles> logger)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        if (NotHome(session!, home) is { } foreign)
        {
            return foreign;
        }
        if (!options.IsBox)
        {
            return Errors.NotABox();
        }
        if (options.IsSetup)
        {
            return Errors.SetupMode();
        }
        var config = files.ReadJson(files.Config);
        if (config is null)
        {
            return Errors.NotFound();
        }
        if (files.Exists(files.CertRenewFlag))
        {
            return Errors.Conflict(ErrorCodes.RenewalRunning, "A renewal request is with the box agent; wait for its result.");
        }
        var requestId = Ulids.New();
        files.WriteText(files.CertRenewFlag, requestId + "\n");
        var started = Stopwatch.StartNew();
        while (started.Elapsed < options.ApplyTimeout)
        {
            var result = files.ReadJson(files.CertRenewResult);
            if (result is not null && Fields.String(result, "requestId") == requestId)
            {
                logger.LogInformation("certificate renewal started by device {Device}", session!.DeviceId);
                return Wire.Ok(CertBlockOf(reader.Current(), config, options), 202);
            }
            await Task.Delay(Limits.BoxApplyPoll, context.RequestAborted);
        }
        if (files.ReadText(files.CertRenewFlag)?.Trim() == requestId)
        {
            files.Delete(files.CertRenewFlag);
        }
        return new ErrorResult(504, ErrorCodes.AgentTimeout, $"The box agent did not take the renewal request within {options.ApplyTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
    }

    // The agent's cert block, or — before the agent has reported one — the name the box holds and
    // nothing else (never a faked field).
    private static JsonObject CertBlockOf(JsonObject status, JsonObject config, HubOptions options)
    {
        if (status["cert"] is JsonObject cert)
        {
            return Fields.Clone(cert);
        }
        var boxName = config["association"] is JsonObject association ? Fields.String(association, "boxName") : null;
        return new JsonObject { ["name"] = $"{boxName ?? options.Name}.box.{options.Domain}", ["daysLeft"] = null };
    }

    private static async Task<IResult> PutConfig(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, OpenApiContract contract, SqliteStore store, ILogger<BoxFiles> logger)
    {
        var (session, error) = Guard.AdminOrSetup(context);
        if (error is not null)
        {
            return error;
        }
        if (NotHome(session!, home) is { } foreign)
        {
            return foreign;
        }
        if (!options.IsBox)
        {
            return Errors.NotABox();
        }
        var read = await Bodies.Json(context);
        if (read.Error is not null)
        {
            return read.Error;
        }
        if (read.Node is not JsonObject body)
        {
            return Errors.InvalidBody("", "The configuration must be a JSON object.");
        }
        var invalid = BoxConfigs.Validate(contract, body);
        if (invalid is not null)
        {
            return invalid;
        }
        // The passwords are hashed now and applied with the rest on POST /box/apply; they never
        // reach the file or the agent.
        foreach (var (field, key) in new[] { (BoxConfigs.StaffPassword, PendingStaffHash), (BoxConfigs.AdminPassword, PendingAdminHash) })
        {
            if (Fields.String(body, field) is { } password)
            {
                store.PutMeta(key, Passwords.Hash(password));
                body.Remove(field);
            }
        }
        BoxConfigs.KeepStoredToken(body, files.ReadJson(files.Config));
        files.WriteJson(files.Config, body);
        logger.LogInformation("box configuration saved by {Role}; apply pending", session!.Role);
        return Wire.Ok(BoxConfigs.Readable(body));
    }

    // Writes the flag with a request id and waits for the agent's result that names it. The wait
    // does not end with the request (P5-35): the apply restarts the box's wifi, so the browser that
    // asked is often gone before the agent answers, and the passwords must still become the
    // association's with the rest; the answer is kept for the status (LastApplyAnswer), where a
    // wizard that lost it reads it.
    private static async Task<IResult> Apply(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, SqliteStore store, TimeProvider clock, LastApplyAnswer lastApply, ILogger<BoxFiles> logger)
    {
        var (session, error) = Guard.AdminOrSetup(context);
        if (error is not null)
        {
            return error;
        }
        if (NotHome(session!, home) is { } foreign)
        {
            return foreign;
        }
        if (!options.IsBox)
        {
            return Errors.NotABox();
        }
        if (!files.Exists(files.Config))
        {
            return Errors.NotFound();
        }
        if (files.Exists(files.ApplyFlag))
        {
            return Errors.Conflict(ErrorCodes.ApplyRunning, "An apply is running; wait for its result.");
        }
        var requestId = Ulids.New();
        files.WriteText(files.ApplyFlag, requestId + "\n");
        var started = Stopwatch.StartNew();
        while (started.Elapsed < options.ApplyTimeout)
        {
            var result = files.ReadJson(files.ApplyResult);
            if (result is not null && Fields.String(result, "requestId") == requestId)
            {
                result.Remove("requestId");
                result["items"] = MergePasswords(result["items"] as JsonArray, ApplyPendingPasswords(store, session!.AssociationId, clock.GetUtcNow()));
                lastApply.Keep(result);
                logger.LogInformation("box configuration applied: {Items}", Summary(result));
                return Wire.Ok(result);
            }
            // Not context.RequestAborted: see above.
            await Task.Delay(Limits.BoxApplyPoll, CancellationToken.None);
        }
        // The agent did not take the request: the flag must not block the next one.
        if (files.ReadText(files.ApplyFlag)?.Trim() == requestId)
        {
            files.Delete(files.ApplyFlag);
        }
        return new ErrorResult(504, ErrorCodes.AgentTimeout, $"The box agent gave no result within {options.ApplyTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
    }

    // The hashes PUT /box/config left pending become the association's passwords; that role's
    // sessions end (the same rule as POST /admin/password). `applied` when there was something.
    private static string ApplyPendingPasswords(SqliteStore store, string associationId, DateTimeOffset now)
    {
        var applied = false;
        foreach (var (key, role) in new[] { (PendingStaffHash, Roles.Staff), (PendingAdminHash, Roles.Admin) })
        {
            var hash = store.GetMeta(key);
            if (string.IsNullOrEmpty(hash))
            {
                continue;
            }
            store.SetPasswordHash(associationId, role, hash, now);
            store.DeleteSessionsForRole(associationId, role);
            store.PutMeta(key, "");
            applied = true;
        }
        return applied ? "applied" : "unchanged";
    }

    private static JsonArray MergePasswords(JsonArray? items, string passwords)
    {
        var merged = new JsonArray();
        var seen = false;
        foreach (var node in items ?? [])
        {
            if (node is JsonObject item && Fields.String(item, "item") == "passwords")
            {
                merged.Add(new JsonObject { ["item"] = "passwords", ["result"] = passwords, ["reason"] = null });
                seen = true;
            }
            else
            {
                merged.Add(node?.DeepClone());
            }
        }
        if (!seen)
        {
            merged.Add(new JsonObject { ["item"] = "passwords", ["result"] = passwords, ["reason"] = null });
        }
        return merged;
    }

    private static string Summary(JsonObject result)
    {
        return string.Join(", ", (result["items"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(i => $"{Fields.String(i, "item")} {Fields.String(i, "result")}"));
    }

    private static IResult Reboot(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, TimeProvider clock, ILogger<BoxFiles> logger)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        if (NotHome(session!, home) is { } foreign)
        {
            return foreign;
        }
        if (!options.IsBox)
        {
            return Errors.NotABox();
        }
        files.WriteText(files.RebootFlag, Timestamps.Wire(clock.GetUtcNow()) + "\n");
        logger.LogWarning("reboot requested by device {Device}", session!.DeviceId);
        return Results.StatusCode(202);
    }

    private static async Task<IResult> FactoryReset(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, Presence presence, Audit audit, TimeProvider clock, ILogger<BoxFiles> logger)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        if (NotHome(session!, home) is { } foreign)
        {
            return foreign;
        }
        if (!options.IsBox)
        {
            return Errors.NotABox();
        }
        var (_, bodyError) = await Bodies.Shaped(context, "FactoryResetRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var now = clock.GetUtcNow();
        if (!presence.IsOpen(now))
        {
            return Errors.Forbidden(ErrorCodes.PresenceRequired, "Press the box's button and try again within ten minutes.");
        }
        audit.Write(context, session!.AssociationId, AuditEvents.FactoryReset, session.DeviceId, role: session.Role);
        files.WriteText(files.FactoryResetFlag, Timestamps.Wire(now) + "\n");
        logger.LogWarning("factory reset requested by device {Device}; the agent wipes /data and reboots", session.DeviceId);
        return Results.StatusCode(202);
    }
}
