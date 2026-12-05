using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Http;

// Discovery: the hub's identity, liveness, versions, and the served OpenAPI document.
public static class DiscoveryRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/.well-known/bcentral-hub.json", Identity)
            .Operation("getHubIdentity", [(200, "HubIdentity")]);
        app.MapGet("/healthz", Health)
            .Operation("getHealth", [(200, "Health"), (503, "Error")]);
        app.MapGet("/version", Version)
            .Operation("getVersion", [(200, "Version")]);
        // The contract itself, as JSON. Not an operation of the contract: the equality test
        // exempts exactly this route (see OpenApiTests).
        app.MapGet("/openapi.json", (OpenApiContract contract) => Wire.Ok(contract.Document));
    }

    private static IResult Identity(HubIdentityInfo hub, HubOptions options, AppInfo app)
    {
        return Wire.Ok(new JsonObject
        {
            ["hubId"] = hub.HubId,
            ["name"] = options.Name,
            ["hubRole"] = options.Role,
            ["publicKey"] = Fields.Clone(hub.PublicKey),
            ["domain"] = options.Domain,
            ["appVersion"] = app.Version,
            ["hubVersion"] = HubOptions.HubVersion,
        });
    }

    private static IResult Health(SqliteStore store)
    {
        try
        {
            store.EventSeq();
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return new ErrorResult(503, ErrorCodes.StoreUnavailable, "The store does not answer.");
        }
        return Wire.Ok(new JsonObject { ["ok"] = true });
    }

    private static IResult Version(HubOptions options, AppInfo app, OpenApiContract contract)
    {
        var body = new JsonObject
        {
            ["hubVersion"] = HubOptions.HubVersion,
            ["appVersion"] = app.Version,
            ["contractVersion"] = contract.Version,
        };
        if (options.ImageVersion is not null)
        {
            body["imageVersion"] = options.ImageVersion;
        }
        return Wire.Ok(body);
    }
}

// The radio routes exist and answer 503 no_radio_here until P4-05 gives the hub its companion;
// a session is required first, as the contract says.
public static class RadioRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/radio/state", NoRadio)
            .Operation("getRadioState", [(200, "RadioState"), (401, "Error"), (503, "Error")]);
        app.MapGet("/radio/contacts", NoRadio)
            .Operation("getRadioContacts", [(200, "CompanionContact[]"), (401, "Error"), (503, "Error")]);
        app.MapPost("/radio/send", NoRadio)
            .Operation("sendMessage", [(201, "journal:journalEntry"), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (429, "Error"), (503, "Error")], body: "SendRequest");
        app.MapPost("/radio/send-all", NoRadio)
            .Operation("sendToAll", [(201, "SendAllResponse"), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (429, "Error"), (503, "Error")], body: "SendAllRequest");
        app.MapPost("/radio/retry", NoRadio)
            .Operation("retryMessage", [(200, "QueueState"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (503, "Error")], body: "MessageAction");
        app.MapPost("/radio/cancel", NoRadio)
            .Operation("cancelMessage", [(200, "QueueState"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (503, "Error")], body: "MessageAction");
        app.MapPost("/radio/give-up", NoRadio)
            .Operation("giveUpMessage", [(201, "journal:journalEntry"), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (503, "Error")], body: "GiveUpRequest");
    }

    private static IResult NoRadio(HttpContext context, SqliteStore store)
    {
        var (session, error) = Guard.StaffOrAdmin(context);
        if (error is not null)
        {
            return error;
        }
        var box = store.Peers(session!.AssociationId).FirstOrDefault(p => Fields.String(p, "role") == HubOptions.RoleBox);
        return Errors.NoRadioHere(box is null ? null : Fields.RequireString(box, "url"));
    }
}

// The box portal's routes exist and answer 501: not_a_box on an internet hub, not_implemented on a
// box until P4-09 brings the agent.
public static class BoxRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/box/status", Stub)
            .Operation("getBoxStatus", [(200, "BoxStatus"), (401, "Error"), (501, "Error")]);
        app.MapGet("/box/config", Stub)
            .Operation("getBoxConfig", [(200, "BoxConfig"), (401, "Error"), (403, "Error"), (501, "Error")]);
        app.MapPut("/box/config", Stub)
            .Operation("putBoxConfig", [(200, "BoxConfig"), (400, "Error"), (401, "Error"), (403, "Error"), (501, "Error")], body: "BoxConfig");
        app.MapPost("/box/apply", Stub)
            .Operation("applyBoxConfig", [(200, "ApplyResult"), (401, "Error"), (403, "Error"), (409, "Error"), (501, "Error"), (504, "Error")]);
        app.MapPost("/box/reboot", Stub)
            .Operation("rebootBox", [(202, null), (401, "Error"), (403, "Error"), (501, "Error")]);
        app.MapPost("/box/factory-reset", Stub)
            .Operation("factoryResetBox", [(202, null), (400, "Error"), (401, "Error"), (403, "Error"), (501, "Error")], body: "FactoryResetRequest");
    }

    private static IResult Stub(HttpContext context, HubOptions options)
    {
        var (_, error) = Guard.AdminOrSetup(context);
        if (error is not null)
        {
            return error;
        }
        return options.IsBox ? Errors.NotImplemented("the box agent (P4-09)") : Errors.NotABox();
    }
}
