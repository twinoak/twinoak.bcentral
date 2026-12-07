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
        // The contract itself, as JSON; an operation of the contract like any other since P5-02.
        app.MapGet("/openapi.json", (OpenApiContract contract) => Wire.Ok(contract.Document))
            .Operation("getOpenApiDocument", [(200, "OpenApiDocument")]);
    }

    private static IResult Identity(HubIdentityInfo hub, HubOptions options, AppInfo app, Auth.HomeAssociation home)
    {
        return Wire.Ok(new JsonObject
        {
            ["hubId"] = hub.HubId,
            ["name"] = options.Name,
            ["hubRole"] = options.Role,
            // The association this hub serves: a box compares it with its own before it pairs.
            ["associationId"] = home.AssociationId,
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
