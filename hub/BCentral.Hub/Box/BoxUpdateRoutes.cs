using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Derive;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// /box/updates*: the portal's Updates card (P5-11; sync-api.openapi.yaml, box). The box updates
// itself from the releases its repository publishes on GitHub, and every part of that is the
// agent's (box/agent/box_update.py), as root on the host: the list, the download, the signature,
// the write to the other slot, the trial boot. The hub — a container without a capability — reads
// the list the agent publishes (updates.json), adds the one fact only it knows (an operation is
// open), and hands the agent a request through a flag file, as it does for apply and renew. The
// agent judges every request again; nothing here is what keeps a wrong update off the box.
public static class BoxUpdateRoutes
{
    // Typed by the admin, exactly, to install while an operation is open (the contract's
    // BoxUpdateInstallRequest.confirmOpenOperation): the box, its radio and the staff wifi are
    // away for minutes.
    public const string OpenOperationConfirmation = "Indsatsen er åben — opdatér alligevel";

    // BoxUpdateStatus.state while an install is under way.
    private static readonly string[] RunningStates = ["downloading", "verifying", "writing", "rebooting"];

    public static void Map(WebApplication app)
    {
        app.MapGet("/box/updates", Updates)
            .Operation("getBoxUpdates", [(200, "BoxUpdates"), (401, "Error"), (403, "Error"), (404, "Error"), (501, "Error"), (503, "Error")]);
        app.MapPost("/box/updates/check", Check)
            .Operation("checkBoxUpdates", [(202, null), (401, "Error"), (403, "Error"), (409, "Error"), (501, "Error"), (503, "Error")]);
        app.MapPost("/box/updates/install", Install)
            .Operation("installBoxUpdate", [(202, null), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (501, "Error"), (503, "Error"), (504, "Error")], body: "BoxUpdateInstallRequest");
    }

    // Admin, the home association, a box — in the contract's order.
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

    private static IResult Updates(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, SqliteStore store)
    {
        var (_, error) = Admin(context, options, home);
        if (error is not null)
        {
            return error;
        }
        var list = files.ReadJson(files.Updates);
        if (list is null)
        {
            // The agent has published nothing yet (a box that has just booted, or an agent older
            // than P5-11).
            return Errors.NotFound();
        }
        list["operationOpen"] = OperationOpen(store, home.AssociationId);
        return Wire.Ok(list);
    }

    private static IResult Check(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, BoxStatusReader reader, ILogger<BoxFiles> logger)
    {
        var (session, error) = Admin(context, options, home);
        if (error is not null)
        {
            return error;
        }
        var status = reader.Current();
        if (Running(status, files))
        {
            return Errors.Conflict(ErrorCodes.UpdateRunning, "An update is being installed; the list is read again when it is done.");
        }
        if (!UplinkUp(status))
        {
            return NoUplink();
        }
        files.WriteText(files.UpdateCheckFlag, Ulids.New() + "\n");
        logger.LogInformation("release list refresh requested by device {Device}", session!.DeviceId);
        return Results.StatusCode(202);
    }

    private static async Task<IResult> Install(HttpContext context, HubOptions options, HomeAssociation home, BoxFiles files, BoxStatusReader reader, SqliteStore store, TimeProvider clock, ILogger<BoxFiles> logger)
    {
        var (session, error) = Admin(context, options, home);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "BoxUpdateInstallRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var tag = Fields.RequireString(body!, "tag");
        var release = (files.ReadJson(files.Updates)?["releases"] as JsonArray)?
            .OfType<JsonObject>()
            .FirstOrDefault(candidate => Fields.String(candidate, "tag") == tag);
        if (release is null)
        {
            return Errors.NotFound();
        }
        var status = reader.Current();
        if (Running(status, files))
        {
            return Errors.Conflict(ErrorCodes.UpdateRunning, "An update is being installed; wait for its result.");
        }
        var state = Fields.String(release, "state");
        if (state is not ("newer" or "older"))
        {
            // With the agent's code for it (P5-19), where the list has one.
            var listed = Fields.String(release, "reasonCode") ?? (state == "installed" ? "already_installed" : null);
            return Errors.Conflict(ErrorCodes.CannotInstall, Fields.String(release, "reason") ?? $"{tag} is the version this box runs.", listed is null ? null : new JsonObject { ["reasonCode"] = listed });
        }
        if (!UplinkUp(status))
        {
            return NoUplink();
        }
        if (OperationOpen(store, home.AssociationId) && Fields.String(body!, "confirmOpenOperation") != OpenOperationConfirmation)
        {
            return Errors.Conflict(ErrorCodes.OperationOpen, "An operation is open: the box will be away for some minutes. Type the confirmation to install all the same.");
        }

        var requestId = Ulids.New();
        // The admin's device goes with the request (P5-19): the agent keeps it in the update's
        // record, and the audit row of the start names it — whichever slot's hub writes it.
        files.WriteJson(files.UpdateInstallFlag, new JsonObject { ["requestId"] = requestId, ["tag"] = tag, ["deviceId"] = session!.DeviceId });
        var started = Stopwatch.StartNew();
        while (started.Elapsed < options.ApplyTimeout)
        {
            var answer = files.ReadJson(files.UpdateInstallResult);
            if (answer is not null && Fields.String(answer, "requestId") == requestId)
            {
                if (answer["accepted"] is JsonValue accepted && accepted.TryGetValue<bool>(out var yes) && yes)
                {
                    logger.LogWarning("update to {Tag} started by device {Device}; the box reboots into it when it is written", tag, session!.DeviceId);
                    // The started row now, not at the watcher's next look: the admin sees it at once.
                    UpdateAudit.Write(store, home.AssociationId, files.ReadJson(files.UpdateRecord), clock.GetUtcNow());
                    return Results.StatusCode(202);
                }
                // The agent's own refusal: it judges the request against what the box is, not
                // against what the hub said.
                var reason = Fields.String(answer, "reason") ?? "The box agent refused the update.";
                // The reason as a code (P5-19; the contract's UpdateReasonCode): the portal shows
                // its own sentence for it, and the agent's where it has none.
                var reasonCode = Fields.String(answer, "reasonCode");
                logger.LogWarning("update to {Tag} refused by the box agent ({Code}): {Reason}", tag, reasonCode ?? "no code", reason);
                return Fields.String(answer, "code") switch
                {
                    ErrorCodes.UpdateRunning => Errors.Conflict(ErrorCodes.UpdateRunning, "An update is being installed; wait for its result."),
                    ErrorCodes.NotFound => Errors.NotFound(),
                    _ => Errors.Conflict(ErrorCodes.CannotInstall, reason, reasonCode is null ? null : new JsonObject { ["reasonCode"] = reasonCode }),
                };
            }
            await Task.Delay(Limits.BoxApplyPoll, context.RequestAborted);
        }
        // The agent did not take the request: the flag must not start an update later, unasked.
        if (files.ReadJson(files.UpdateInstallFlag) is { } pending && Fields.String(pending, "requestId") == requestId)
        {
            files.Delete(files.UpdateInstallFlag);
        }
        return new ErrorResult(504, ErrorCodes.AgentTimeout, $"The box agent did not answer the update request within {options.ApplyTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
    }

    private static ErrorResult NoUplink()
    {
        return new ErrorResult(503, ErrorCodes.NoUplink, "The box has no uplink: releases are read and downloaded from GitHub.");
    }

    // An install is under way: the agent says so in its status, or a request is still with it.
    private static bool Running(JsonObject status, BoxFiles files)
    {
        return files.Exists(files.UpdateInstallFlag)
            || (status["update"] is JsonObject update && RunningStates.Contains(Fields.String(update, "state")));
    }

    private static bool UplinkUp(JsonObject status)
    {
        return status["uplink"] is JsonObject uplink && uplink["up"] is JsonValue up && up.TryGetValue<bool>(out var yes) && yes;
    }

    // Whether any incident of the association is open — an exercise counts: people are at the
    // table either way.
    public static bool OperationOpen(SqliteStore store, string associationId)
    {
        foreach (var incident in store.AllIncidents(associationId))
        {
            var incidentId = Fields.RequireString(incident, "id");
            if (StatusChain.IsIncidentOpen(Entry.From(store.EntriesReferringTo(associationId, incidentId)), incidentId))
            {
                return true;
            }
        }
        return false;
    }
}
