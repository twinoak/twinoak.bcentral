using System.Text.Json.Nodes;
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
