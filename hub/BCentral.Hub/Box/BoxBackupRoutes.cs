using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// /box/backups*: Settings → Box → Backups and the spare box's "Take over from a stick" (P5-12;
// sync-api.openapi.yaml, box). Everything about the stick is the agent's, as root on the host
// (box/agent/box_backup.py): which stick, the mount, the copies, the encryption, the restore.
// The hub — a container without a capability — serves the list the agent publishes
// (backups.json) and hands the agent requests through flag files, as it does for apply, renew
// and updates. The backup key never reaches this process in the clear: a takeover carries it
// encrypted, in the browser, to a one-time key only the agent holds, and the hub passes those
// bytes on unread. Nothing of it is logged or stored.
public static class BoxBackupRoutes
{
    // The agent decrypts and checks every file of the copy before it answers a takeover request;
    // that takes longer than an apply.
    private const int TakeoverTimeoutFactor = 6;

    public static void Map(WebApplication app)
    {
        app.MapGet("/box/backups", Backups)
            .Operation("getBoxBackups", [(200, "BoxBackups"), (401, "Error"), (403, "Error"), (404, "Error"), (501, "Error"), (503, "Error")]);
        app.MapPost("/box/backups/now", Now)
            .Operation("backUpBoxNow", [(202, null), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (501, "Error"), (503, "Error")]);
        app.MapPost("/box/backups/stick", Stick)
            .Operation("setBackupStick", [(200, "BoxBackups"), (400, "Error"), (401, "Error"), (403, "Error"), (409, "Error"), (501, "Error"), (504, "Error"), (503, "Error")], body: "BackupStickRequest");
        app.MapGet("/box/backups/takeover", TakeoverOffer)
            .Operation("getTakeoverOffer", [(200, "TakeoverOffer"), (403, "Error"), (404, "Error"), (504, "Error")]);
        app.MapPost("/box/backups/takeover", TakeOver)
            .Operation("takeOverFromBackup", [(202, null), (400, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (504, "Error")], body: "TakeoverRequest");
    }

    private static (Session? Session, IResult? Error) Admin(HttpContext context, HubOptions options, HomeAssociation home)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return (null, error);
        }
        if (BoxRoutes.NotHome(session!, home) is { } foreign)
        {
            return (null, foreign);
        }
        return options.IsBox ? (session, null) : (null, Errors.NotABox());
    }

    private static IResult Backups(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files)
    {
        var (_, error) = Admin(context, options, home);
        if (error is not null)
        {
            return error;
        }
        // 404 until the agent has published a list (a box that has just booted, or an agent
        // older than P5-12).
        return files.ReadJson(files.Backups) is { } list ? Wire.Ok(list) : Errors.NotFound();
    }

    private static IResult Now(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, ILogger<BoxFiles> logger)
    {
        var (session, error) = Admin(context, options, home);
        if (error is not null)
        {
            return error;
        }
        var list = files.ReadJson(files.Backups);
        if (list is null)
        {
            return Errors.NotFound();
        }
        if (Fields.Boolean(list, "running") == true || files.Exists(files.BackupNowFlag))
        {
            return Errors.Conflict(ErrorCodes.BackupRunning, "A backup is being written; wait for its result.");
        }
        if (Fields.String(list, "recipient") is null)
        {
            return Errors.Conflict(ErrorCodes.NoBackupKey, "This box has no backup key yet; make one under Settings → Box → Backups.");
        }
        if (list["stick"] is not JsonObject stick || Fields.String(stick, "state") != "adopted")
        {
            return Errors.Conflict(ErrorCodes.NoStick, "No stick that this box uses for backups is plugged in.");
        }
        files.WriteText(files.BackupNowFlag, Ulids.New() + "\n");
        logger.LogInformation("backup to the stick requested by device {Device}", session!.DeviceId);
        return Results.StatusCode(202);
    }

    private static async Task<IResult> Stick(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, ILogger<BoxFiles> logger)
    {
        var (session, error) = Admin(context, options, home);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "BackupStickRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var action = Fields.RequireString(body!, "action");
        if (files.Exists(files.BackupStickFlag))
        {
            return Errors.Conflict(ErrorCodes.BackupRunning, "A stick request is with the box agent; wait for its result.");
        }
        var requestId = Ulids.New();
        files.WriteJson(files.BackupStickFlag, new JsonObject { ["requestId"] = requestId, ["action"] = action });
        var answer = await Await(files, files.BackupStickResult, requestId, options.ApplyTimeout, context.RequestAborted);
        if (answer is null)
        {
            Withdraw(files, files.BackupStickFlag, requestId);
            return Timeout(options.ApplyTimeout);
        }
        if (!Accepted(answer))
        {
            var reason = Fields.String(answer, "reason") ?? "The box agent refused the stick.";
            logger.LogWarning("stick {Action} refused by the box agent: {Reason}", action, reason);
            return Errors.Conflict(Fields.String(answer, "code") == ErrorCodes.NoStick ? ErrorCodes.NoStick : ErrorCodes.StickRefused, reason);
        }
        logger.LogWarning("backup stick: {Action} by device {Device}", action, session!.DeviceId);
        return files.ReadJson(files.Backups) is { } list ? Wire.Ok(list) : Errors.NotFound();
    }

    // The two takeover routes have no session: a spare box that was never set up has no admin.
    // The proof is the place — setup mode, the box's own setup wifi — the press on the box's
    // button, and for the POST the backup key from the admin card, without which nothing on the
    // stick opens. Everywhere else they are 404, like GET /box/presence.
    private static IResult? TakeoverGuard(HubOptions options, Presence presence, TimeProvider clock)
    {
        if (!options.IsBox || !options.IsSetup)
        {
            return Errors.NotFound();
        }
        if (!presence.IsOpen(clock.GetUtcNow()))
        {
            return Errors.Forbidden(ErrorCodes.PresenceRequired, "Press the box's button and try again within ten minutes.");
        }
        return null;
    }

    private static async Task<IResult> TakeoverOffer(HttpContext context, HubOptions options, BoxFiles files, Presence presence, TimeProvider clock)
    {
        if (TakeoverGuard(options, presence, clock) is { } refused)
        {
            return refused;
        }
        var requestId = Ulids.New();
        files.WriteText(files.TakeoverOfferFlag, requestId + "\n");
        var answer = await Await(files, files.TakeoverOffer, requestId, options.ApplyTimeout, context.RequestAborted);
        if (answer is null)
        {
            if (files.ReadText(files.TakeoverOfferFlag)?.Trim() == requestId)
            {
                files.Delete(files.TakeoverOfferFlag);
            }
            return Timeout(options.ApplyTimeout);
        }
        answer.Remove("requestId");
        context.Response.Headers.CacheControl = "no-store";
        return Wire.Ok(answer);
    }

    private static async Task<IResult> TakeOver(HttpContext context, HubOptions options, BoxFiles files, Presence presence, TimeProvider clock, ILogger<BoxFiles> logger)
    {
        if (TakeoverGuard(options, presence, clock) is { } refused)
        {
            return refused;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "TakeoverRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        if (files.Exists(files.TakeoverFlag))
        {
            return Errors.Conflict(ErrorCodes.BackupRunning, "A takeover request is with the box agent; wait for its result.");
        }
        var requestId = Ulids.New();
        var copy = Fields.RequireString(body!, "copy");
        files.WriteJson(files.TakeoverFlag, new JsonObject
        {
            ["requestId"] = requestId,
            ["copy"] = copy,
            ["boxName"] = Fields.RequireString(body!, "boxName"),
            // Ciphertext for the agent's one-time key; this process cannot read it.
            ["encryptedKey"] = Fields.RequireString(body!, "encryptedKey"),
        });
        var wait = options.ApplyTimeout * TakeoverTimeoutFactor;
        var answer = await Await(files, files.TakeoverResult, requestId, wait, context.RequestAborted);
        if (answer is null)
        {
            Withdraw(files, files.TakeoverFlag, requestId);
            return Timeout(wait);
        }
        if (!Accepted(answer))
        {
            // The agent names the file that failed; nothing was written.
            var reason = Fields.String(answer, "reason") ?? "The box agent refused the takeover.";
            logger.LogWarning("takeover from copy {Copy} refused by the box agent: {Reason}", copy, reason);
            return Errors.Conflict(ErrorCodes.TakeoverRefused, reason);
        }
        logger.LogWarning("takeover from copy {Copy} started: the box restores the backup and restarts as the association's box", copy);
        return Results.StatusCode(202);
    }

    private static async Task<JsonObject?> Await(BoxFiles files, string path, string requestId, TimeSpan wait, CancellationToken cancel)
    {
        var started = Stopwatch.StartNew();
        while (started.Elapsed < wait)
        {
            var answer = files.ReadJson(path);
            if (answer is not null && Fields.String(answer, "requestId") == requestId)
            {
                return answer;
            }
            await Task.Delay(Limits.BoxApplyPoll, cancel);
        }
        return null;
    }

    private static bool Accepted(JsonObject answer)
    {
        return Fields.Boolean(answer, "accepted") == true;
    }

    // The agent did not take the request: the flag must not start anything later, unasked.
    private static void Withdraw(BoxFiles files, string flag, string requestId)
    {
        if (files.ReadJson(flag) is { } pending && Fields.String(pending, "requestId") == requestId)
        {
            files.Delete(flag);
        }
    }

    private static ErrorResult Timeout(TimeSpan wait)
    {
        return new ErrorResult(504, ErrorCodes.AgentTimeout, $"The box agent did not answer within {wait.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
    }
}
