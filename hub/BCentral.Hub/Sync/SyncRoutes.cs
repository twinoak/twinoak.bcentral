using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.Http;

namespace BCentral.Hub.Sync;

// /sync/*: summary, since, the three mutable shapes, and the two pushes (sync-protocol.md, "One
// round, client to hub"). Every accepted object is fanned out to /events.
public static class SyncRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/sync/summary", Summary)
            .Operation("getSyncSummary", [(200, "SyncSummary"), (401, "Error")]);
        app.MapGet("/sync/since", Since)
            .Operation("getEntriesSince", [(200, "EntriesPage"), (400, "Error"), (401, "Error"), (404, "Error")], query: ["device!", "seq!", "limit"]);
        app.MapGet("/sync/incidents", Incidents)
            .Operation("getIncidentsSince", [(200, "IncidentsPage"), (401, "Error")], query: ["since", "limit", "next"]);
        app.MapGet("/sync/register", Register)
            .Operation("getRegisterSince", [(200, "RegisterPage"), (401, "Error")], query: ["since", "limit", "next"]);
        app.MapGet("/sync/devices", DevicesSince)
            .Operation("getDevicesSince", [(200, "DevicesPage"), (401, "Error")], query: ["since", "limit", "next"]);
        app.MapPost("/sync/devices", PushDevices)
            .Operation("pushDevices", [(200, "PushResult"), (400, "Error"), (401, "Error"), (403, "Error"), (413, "Error")], body: "DevicesPush");
        app.MapPost("/sync/entries", PushEntries)
            .Operation("pushEntries", [(200, "PushResult"), (400, "Error"), (401, "Error"), (403, "Error"), (413, "Error")], body: "journal");
        app.MapPost("/sync/passwords", PushPasswords)
            .Operation("pushPasswords", [(204, null), (400, "Error"), (401, "Error"), (403, "Error")], body: "PasswordHashes");
    }

    // A paired hub pushes the association's two hashes (P4-11): the newest updatedAt wins, and a
    // role whose hash changed is logged out here, as POST /admin/password does.
    private static async Task<IResult> PushPasswords(HttpContext context, SqliteStore store, Audit audit, ILogger<SqliteStore> logger)
    {
        var (session, error) = Guard.Hub(context);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "PasswordHashes");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var associationId = session!.AssociationId;
        var held = store.Association(associationId);
        var staff = Fields.RequireString(body!, "staffPasswordHash");
        var admin = Fields.RequireString(body!, "adminPasswordHash");
        var updatedAt = Timestamps.Wire(Timestamps.Parse(Fields.RequireString(body!, "updatedAt")));
        if (!store.ReplacePasswordHashesIfNewer(associationId, staff, admin, updatedAt))
        {
            return Results.NoContent();
        }
        var changed = new List<string>();
        if (held?.StaffPasswordHash != staff)
        {
            store.DeleteSessionsForRole(associationId, Roles.Staff);
            changed.Add(Roles.Staff);
        }
        if (held?.AdminPasswordHash != admin)
        {
            store.DeleteSessionsForRole(associationId, Roles.Admin);
            changed.Add(Roles.Admin);
        }
        foreach (var role in changed)
        {
            audit.Write(context, associationId, AuditEvents.PasswordChanged, session.DeviceId, role: role, detail: "synced from peer " + session.DeviceId);
        }
        logger.LogInformation("password hashes taken from peer {Peer}: {Roles} changed", session.DeviceId, changed.Count == 0 ? "no role" : string.Join(" and ", changed));
        return Results.NoContent();
    }

    private static IResult Summary(HttpContext context, SqliteStore store, HubIdentityInfo hub)
    {
        var (session, error) = Guard.Device(context);
        if (error is not null)
        {
            return error;
        }
        var summary = store.Summary(session!.AssociationId);
        return Wire.Ok(new JsonObject
        {
            ["hubId"] = hub.HubId,
            ["devices"] = new JsonArray(summary.Devices.Select(d => (JsonNode)new JsonObject { ["deviceId"] = d.DeviceId, ["maxSeq"] = d.MaxSeq }).ToArray()),
            ["incidentsUpdatedAt"] = summary.IncidentsUpdatedAt,
            ["registerUpdatedAt"] = summary.RegisterUpdatedAt,
            ["devicesUpdatedAt"] = summary.DevicesUpdatedAt,
            ["eventSeq"] = store.EventSeq(),
        });
    }

    private static IResult Since(HttpContext context, SqliteStore store, HubIdentityInfo hub)
    {
        var (session, error) = Guard.Device(context);
        if (error is not null)
        {
            return error;
        }
        var (device, deviceError) = Params.Ulid(context, "device", required: true);
        if (deviceError is not null)
        {
            return deviceError;
        }
        var (seq, seqError) = Params.NonNegative(context, "seq", required: true);
        if (seqError is not null)
        {
            return seqError;
        }
        var (limit, limitError) = Params.Limit(context);
        if (limitError is not null)
        {
            return limitError;
        }
        var page = store.Since(session!.AssociationId, device!, seq, limit);
        if (page is null)
        {
            return Errors.NotFound();
        }
        return Wire.Ok(new JsonObject
        {
            ["hubId"] = hub.HubId,
            ["deviceId"] = device,
            ["entries"] = new JsonArray(page.Entries.Select(e => (JsonNode)e).ToArray()),
            ["nextSeq"] = page.NextSeq,
        });
    }

    private static IResult Incidents(HttpContext context, SqliteStore store)
    {
        return Mutable(context, "incidents", (associationId, since, limit, cursor) => store.IncidentsSince(associationId, since, limit, cursor));
    }

    private static IResult Register(HttpContext context, SqliteStore store)
    {
        return Mutable(context, "register", (associationId, since, limit, cursor) => store.RegisterSince(associationId, since, limit, cursor));
    }

    private static IResult DevicesSince(HttpContext context, SqliteStore store)
    {
        return Mutable(context, "devices", (associationId, since, limit, cursor) => store.DevicesSince(associationId, since, limit, cursor));
    }

    private static IResult Mutable(HttpContext context, string name, Func<string, string?, int, string?, MutablePage> read)
    {
        var (session, error) = Guard.Device(context);
        if (error is not null)
        {
            return error;
        }
        var (since, sinceError) = Params.DateTime(context, "since");
        if (sinceError is not null)
        {
            return sinceError;
        }
        var (limit, limitError) = Params.Limit(context);
        if (limitError is not null)
        {
            return limitError;
        }
        var (cursor, cursorError) = Params.Cursor(context);
        if (cursorError is not null)
        {
            return cursorError;
        }
        MutablePage page;
        try
        {
            page = read(session!.AssociationId, since, limit, cursor);
        }
        catch (ArgumentException)
        {
            return Errors.InvalidBody("/next", "next is not a cursor this hub issued.");
        }
        return Wire.Ok(new JsonObject
        {
            [name] = new JsonArray(page.Items.Select(i => (JsonNode)i).ToArray()),
            ["next"] = page.Next,
        });
    }

    // Peer hubs push devices: union by deviceId, newest updatedAt wins, revoked sticky.
    private static async Task<IResult> PushDevices(HttpContext context, SqliteStore store, OpenApiContract contract, EventBus events)
    {
        var (session, error) = Guard.Hub(context);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "DevicesPush");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var accepted = 0;
        var known = 0;
        var rejected = new JsonArray();
        var published = new List<JsonObject>();
        var associationId = session!.AssociationId;
        foreach (var node in (JsonArray)body!["devices"]!)
        {
            var device = (JsonObject)node!;
            var id = Fields.String(device, "deviceId");
            var failure = contract.Check("Device", device);
            if (failure is not null)
            {
                rejected.Add(Rejected(id, RejectKinds.Device, RejectReasons.InvalidSchema, failure.Pointer));
                continue;
            }
            if (Fields.RequireString(device, "associationId") != associationId)
            {
                // Another tenant's device is unknown here, and nothing says it exists.
                rejected.Add(Rejected(id, RejectKinds.Device, RejectReasons.InvalidSchema, "/associationId"));
                continue;
            }
            var stored = Fields.Clone(device);
            stored.Remove("lastSeenAt");
            var outcome = store.UpsertDevice(associationId, stored, DeviceKeys.Thumbprint(Devices.PublicKey(stored)));
            if (outcome == UpsertOutcome.Accepted)
            {
                accepted++;
                published.Add(stored);
                if (Devices.IsRevoked(stored))
                {
                    // Its sessions answer 401 device_revoked from now on (Sessions.Resolve).
                    events.CloseStreamsOf(associationId, Fields.RequireString(stored, "deviceId"));
                }
            }
            else
            {
                known++;
            }
        }
        foreach (var device in published)
        {
            events.Publish(associationId, EventNames.Device, device);
        }
        return Wire.Ok(new JsonObject { ["accepted"] = accepted, ["known"] = known, ["rejected"] = rejected });
    }

    // The envelope: validated, unioned (Core), each entry under the ownership rule, each accepted
    // object fanned out as an event.
    private static async Task<IResult> PushEntries(HttpContext context, SqliteStore store, EventBus events, Audit audit, RadioService radio)
    {
        var (session, error) = Guard.Device(context);
        if (error is not null)
        {
            return error;
        }
        var read = await Bodies.Json(context);
        if (read.Error is not null)
        {
            return read.Error;
        }
        if (read.Node is not JsonObject envelope)
        {
            return Errors.InvalidBody("", "The body must be the export envelope.");
        }
        var associationId = session!.AssociationId;
        using var rule = new Ownership(session, store.AllDevices(associationId), store.Association(associationId)?.RequireSignatures ?? true);
        PushResult result;
        try
        {
            result = Union.Import(store, associationId, envelope, rule.Judge);
        }
        catch (InvalidEnvelopeError invalid)
        {
            return Errors.InvalidBody(invalid.Failure.Pointer, invalid.Failure.Message);
        }
        foreach (var rejection in result.Rejected.Where(r => r.Kind == RejectKinds.Entry))
        {
            audit.Write(context, associationId, AuditEvents.EntryRejected, session.DeviceId, role: session.Role, detail: rejection.Reason + " " + rejection.Id);
        }
        foreach (var incident in result.AcceptedIncidents)
        {
            events.Publish(associationId, EventNames.Incident, incident);
        }
        foreach (var entry in result.AcceptedRegister)
        {
            events.Publish(associationId, EventNames.Register, entry);
        }
        foreach (var entry in result.AcceptedEntries)
        {
            events.Publish(associationId, EventNames.Entry, entry);
        }
        if (result.AcceptedRegister.Count > 0 && associationId == radio.Journal.AssociationId)
        {
            // The companion's contact table follows the register (P4-05).
            radio.RegisterChangedExternally();
        }
        var rejected = new JsonArray(result.Rejected.Select(r => (JsonNode)Rejected(r.Id, r.Kind, r.Reason, r.Pointer)).ToArray());
        return Wire.Ok(new JsonObject { ["accepted"] = result.Accepted, ["known"] = result.Known, ["rejected"] = rejected });
    }

    private static JsonObject Rejected(string? id, string kind, string reason, string? pointer)
    {
        var obj = new JsonObject { ["id"] = id ?? "", ["kind"] = kind, ["reason"] = reason };
        if (pointer is not null)
        {
            obj["pointer"] = pointer;
        }
        return obj;
    }
}
