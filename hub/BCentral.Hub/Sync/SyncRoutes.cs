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
            .Operation("getSyncSummary", [(200, "SyncSummary"), (401, "Error"), (503, "Error")]);
        app.MapGet("/sync/since", Since)
            .Operation("getEntriesSince", [(200, "EntriesPage"), (400, "Error"), (401, "Error"), (404, "Error"), (503, "Error")], query: ["device!", "seq!", "limit"]);
        app.MapGet("/sync/incidents", Incidents)
            .Operation("getIncidentsSince", [(200, "IncidentsPage"), (401, "Error"), (503, "Error")], query: ["since", "limit", "next"]);
        app.MapGet("/sync/register", Register)
            .Operation("getRegisterSince", [(200, "RegisterPage"), (401, "Error"), (503, "Error")], query: ["since", "limit", "next"]);
        app.MapGet("/sync/devices", DevicesSince)
            .Operation("getDevicesSince", [(200, "DevicesPage"), (401, "Error"), (503, "Error")], query: ["since", "limit", "next"]);
        app.MapPost("/sync/devices", PushDevices)
            .Operation("pushDevices", [(200, "PushResult"), (400, "Error"), (401, "Error"), (403, "Error"), (413, "Error"), (503, "Error")], body: "DevicesPush");
        app.MapPost("/sync/entries", PushEntries)
            .Operation("pushEntries", [(200, "PushResult"), (400, "Error"), (401, "Error"), (403, "Error"), (413, "Error"), (503, "Error")], body: "journal");
        app.MapPost("/sync/association", PushAssociation)
            .Operation("pushAssociation", [(200, "AssociationData"), (400, "Error"), (401, "Error"), (403, "Error"), (503, "Error")], body: "AssociationData");
    }

    // A paired hub pushes the association data — the two hashes (P4-11) and requireSignatures
    // (P5-02): the newest updatedAt wins, a role whose hash changed is logged out here, as
    // POST /admin/password does, and the answer is what this hub holds after the merge, so the
    // caller takes a newer version back the same way (AssociationSync).
    private static async Task<IResult> PushAssociation(HttpContext context, SqliteStore store, Audit audit, ILogger<SqliteStore> logger)
    {
        var (session, error) = Guard.Hub(context);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "AssociationData");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var associationId = session!.AssociationId;
        var outcome = AssociationSync.Take(store, associationId, body!);
        if (outcome.Taken)
        {
            foreach (var role in outcome.RolesLoggedOut)
            {
                audit.Write(context, associationId, AuditEvents.PasswordChanged, session.DeviceId, role: role, detail: "synced from peer " + session.DeviceId);
            }
            logger.LogInformation("association data taken from peer {Peer}: {Roles} changed", session.DeviceId, outcome.RolesLoggedOut.Count == 0 ? "no password" : string.Join(" and ", outcome.RolesLoggedOut));
        }
        // After the merge both hashes are held: the body's, or this hub's own newer ones.
        return Wire.Ok(AssociationSync.Body(store.Association(associationId))!);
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
            // lastSeenAt and sessions are one hub's own facts about a device; they never travel.
            var stored = Fields.Clone(device);
            stored.Remove("lastSeenAt");
            stored.Remove("sessions");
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
        return Wire.Ok(new JsonObject { ["accepted"] = accepted, ["known"] = known, ["rejected"] = rejected, ["stamped"] = new JsonArray() });
    }

    // The envelope: validated, unioned (Core), each entry under the ownership rule, each accepted
    // object fanned out as an event. A client's incidents and register entries are stored under
    // this hub's stamp (P5-02): the updatedAt it sent is not asked, and is logged at Debug. A
    // hub's push keeps its stamps — another hub set them — and the newest wins.
    private static async Task<IResult> PushEntries(HttpContext context, SqliteStore store, EventBus events, Audit audit, RadioService radio, TimeProvider clock, ILogger<SqliteStore> logger)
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
        var now = clock.GetUtcNow();
        using var rule = new Ownership(session, store.AllDevices(associationId), store.Association(associationId)?.RequireSignatures ?? true, now);
        PushResult result;
        try
        {
            result = Union.Import(store, associationId, envelope, rule.Judge, session.IsHub ? null : now);
        }
        catch (InvalidEnvelopeError invalid)
        {
            return Errors.InvalidBody(invalid.Failure.Pointer, invalid.Failure.Message);
        }
        foreach (var stamped in result.Stamped)
        {
            logger.LogDebug("{Kind} {Id} from device {Device}: the client's updatedAt {Client} is ignored, stamped {Stamp}", stamped.Kind, stamped.Id, session.DeviceId, stamped.ClientUpdatedAt, stamped.HubUpdatedAt);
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
        var rejected = new JsonArray(result.Rejected.Select(r => (JsonNode)Rejected(r.Id, r.Kind, r.Reason, r.Pointer, r.List, r.Index)).ToArray());
        // The stamps this hub holds the client's incidents and register entries under (P5-16).
        var held = new JsonArray(result.Held.Select(h => (JsonNode)new JsonObject { ["id"] = h.Id, ["kind"] = h.Kind, ["updatedAt"] = h.UpdatedAt }).ToArray());
        return Wire.Ok(new JsonObject { ["accepted"] = result.Accepted, ["known"] = result.Known, ["rejected"] = rejected, ["stamped"] = held });
    }

    // RejectedObject on the wire. An object whose id was not read also says where it stood in the
    // pushed body (P5-28): the list and its place in it.
    private static JsonObject Rejected(string? id, string kind, string reason, string? pointer, string? list = null, int? index = null)
    {
        var obj = new JsonObject { ["id"] = id ?? "", ["kind"] = kind, ["reason"] = reason };
        if (pointer is not null)
        {
            obj["pointer"] = pointer;
        }
        if (string.IsNullOrEmpty(id) && list is not null && index is not null)
        {
            obj["list"] = list;
            obj["index"] = index.Value;
        }
        return obj;
    }
}
