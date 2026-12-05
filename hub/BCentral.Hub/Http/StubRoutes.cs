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
