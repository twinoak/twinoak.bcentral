using System.Text.Json.Nodes;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.Http;

namespace BCentral.Hub.Auth;

// /admin/*: the portal's device list, revocation, password change and the audit log. Admin role.
public static class AdminRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/admin/devices", ListDevices)
            .Operation("listDevices", [(200, "Device[]"), (401, "Error"), (403, "Error"), (503, "Error")]);
        app.MapDelete("/admin/devices/{deviceId}", RevokeDevice)
            .Operation("revokeDevice", [(200, "Device"), (401, "Error"), (403, "Error"), (404, "Error"), (503, "Error")]);
        app.MapPost("/admin/password", ChangePassword)
            .Operation("changePassword", [(204, null), (400, "Error"), (401, "Error"), (403, "Error"), (503, "Error")], body: "PasswordChange");
        app.MapGet("/admin/audit", ListAudit)
            .Operation("listAudit", [(200, "AuditPage"), (401, "Error"), (403, "Error"), (503, "Error")], query: ["before", "limit"]);
    }

    private static IResult ListDevices(HttpContext context, SqliteStore store, TimeProvider clock)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        var sessions = store.LiveSessionCounts(session!.AssociationId, clock.GetUtcNow());
        var devices = store.AllDevices(session.AssociationId)
            .OrderByDescending(d => Fields.RequireString(d.Device, "enrolledAt"), StringComparer.Ordinal)
            .Select(d => (JsonNode)Devices.ForAdmin(d, sessions.GetValueOrDefault(Fields.RequireString(d.Device, "deviceId"))));
        return Wire.Ok(new JsonArray(devices.ToArray()));
    }

    private static IResult RevokeDevice(HttpContext context, string deviceId, SqliteStore store, EventBus events, Audit audit, TimeProvider clock)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        if (!Ulids.IsValid(deviceId))
        {
            return Errors.NotFound();
        }
        var row = store.Device(session!.AssociationId, deviceId);
        if (row is null)
        {
            return Errors.NotFound();
        }
        var revoked = Devices.IsRevoked(row.Device) ? row.Device : Devices.Revoked(row.Device, clock.GetUtcNow());
        if (!Devices.IsRevoked(row.Device))
        {
            // The device's sessions are dead from here: every call answers 401 device_revoked
            // (Sessions.Resolve reads the device) and that call removes the rows.
            store.UpsertDevice(session.AssociationId, revoked, DeviceKeys.Thumbprint(Devices.PublicKey(revoked)));
            events.CloseStreamsOf(session.AssociationId, deviceId);
            audit.Write(context, session.AssociationId, AuditEvents.DeviceRevoked, deviceId, role: Devices.Role(revoked), detail: "by " + session.DeviceId);
            events.Publish(session.AssociationId, EventNames.Device, revoked);
        }
        // A revoked device holds no session (every call of its answers 401 from here).
        return Wire.Ok(Devices.ForAdmin(new DeviceRow(session.AssociationId, revoked, row.LastSeenAt), 0));
    }

    private static async Task<IResult> ChangePassword(HttpContext context, SqliteStore store, Audit audit, TimeProvider clock)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "PasswordChange");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var role = Fields.RequireString(body!, "role");
        store.SetPasswordHash(session!.AssociationId, role, Passwords.Hash(Fields.RequireString(body!, "newPassword")), clock.GetUtcNow());
        store.DeleteSessionsForRole(session.AssociationId, role);
        audit.Write(context, session.AssociationId, AuditEvents.PasswordChanged, session.DeviceId, role: role);
        return Results.NoContent();
    }

    private static IResult ListAudit(HttpContext context, SqliteStore store)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        var (before, beforeError) = Params.Ulid(context, "before", required: false);
        if (beforeError is not null)
        {
            return beforeError;
        }
        var (limit, limitError) = Params.Limit(context);
        if (limitError is not null)
        {
            return limitError;
        }
        var rows = store.AuditPage(session!.AssociationId, before, limit + 1);
        var more = rows.Count > limit;
        var page = more ? rows.Take(limit).ToList() : rows;
        return Wire.Ok(new JsonObject
        {
            ["rows"] = new JsonArray(page.Select(r => (JsonNode)r).ToArray()),
            ["next"] = more ? Fields.RequireString(page[^1], "id") : null,
        });
    }
}
