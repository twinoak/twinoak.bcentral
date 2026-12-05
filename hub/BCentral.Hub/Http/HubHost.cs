using System.Net;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;
using BCentral.Hub.Events;
using BCentral.Hub.Peers;
using BCentral.Hub.Sync;
using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = System.Net.IPNetwork;

namespace BCentral.Hub.Http;

// The server: services, the pipeline in the order the security rules need, the routes.
public static class HubHost
{
    // `configure` runs before anything is read from the configuration (the tests add their
    // settings, a TestServer and a log sink there); `clock` replaces the system clock.
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, IClock? clock = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args });
        configure?.Invoke(builder);
        var options = HubOptions.From(builder.Configuration);

        var validator = SchemaValidator.Load(options.Contract);
        var store = SqliteStore.OpenInDirectory(options.Data, validator);
        var contract = OpenApiContract.Load(options.Contract);
        clock ??= new SystemClock();
        var home = new HomeAssociation(store.HomeAssociationId(options.AssociationId));
        store.EnsureAssociation(home.AssociationId, options.StaffPasswordHash, options.AdminPasswordHash, clock.Now);
        var identity = new HubIdentityInfo(store, options);
        EnrolSelf(store, identity, home, options, clock);
        var appDirectory = StaticApp.Locate(options);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(validator);
        builder.Services.AddSingleton(contract);
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton(home);
        builder.Services.AddSingleton(identity);
        builder.Services.AddSingleton(new AppInfo(appDirectory));
        builder.Services.AddSingleton<Nonces>();
        builder.Services.AddSingleton<RateLimits>();
        builder.Services.AddSingleton<Sessions>();
        builder.Services.AddSingleton<Invitations>();
        builder.Services.AddSingleton<Audit>();
        builder.Services.AddSingleton<EventBus>();
        builder.Services.AddSingleton<PeerDirectory>();
        builder.Services.AddSingleton<Presence>();
        builder.Services.AddHttpClient(PeerRoutes.HttpClientName);
        builder.Services.AddCors();

        var app = builder.Build();
        var peers = app.Services.GetRequiredService<PeerDirectory>();
        var limits = app.Services.GetRequiredService<RateLimits>();

        if (options.TrustedProxies.Count > 0)
        {
            var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
            forwarded.KnownProxies.Clear();
            forwarded.KnownIPNetworks.Clear();
            foreach (var proxy in options.TrustedProxies)
            {
                if (IPNetwork.TryParse(proxy, out var network))
                {
                    forwarded.KnownIPNetworks.Add(network);
                }
                else if (IPAddress.TryParse(proxy, out var address))
                {
                    forwarded.KnownProxies.Add(address);
                }
                else
                {
                    throw new ArgumentException($"BCENTRAL_TRUSTED_PROXIES: '{proxy}' is neither an address nor a network");
                }
            }
            app.UseForwardedHeaders(forwarded);
        }

        SecurityHeaders.Use(app, peers);
        RequestGuard.Use(app, limits, clock);
        SetupGate.Use(app, options);
        if (appDirectory is not null)
        {
            StaticApp.UseFiles(app, options, appDirectory);
        }
        app.UseRouting();
        app.UseCors(policy => policy
            .SetIsOriginAllowed(peers.IsAllowedOrigin)
            .AllowCredentials()
            .AllowAnyMethod()
            .WithHeaders("Content-Type", ContractRouteExtensions.CsrfHeader, "Last-Event-ID")
            .WithExposedHeaders("Retry-After")
            .SetPreflightMaxAge(Limits.PreflightMaxAge));
        if (options.CheckResponses)
        {
            ResponseCheck.Use(app, contract);
        }

        DiscoveryRoutes.Map(app);
        AuthRoutes.Map(app);
        AdminRoutes.Map(app);
        SyncRoutes.Map(app);
        EventsRoute.Map(app);
        RadioRoutes.Map(app);
        PeerRoutes.Map(app);
        BoxRoutes.Map(app);
        StaticApp.MapFallback(app, options, appDirectory);

        app.Logger.LogInformation("bcentral hub {Version} as {Role} ({Mode}) for association {Association}, data {Data}, app {App}",
            HubOptions.HubVersion, options.Role, options.Mode, home.AssociationId, Path.GetFullPath(options.Data), appDirectory ?? "(none)");
        return app;
    }

    // The hub is a device of role hub in its home association from the first start, so its own
    // entries (P4-05) pass the ownership rule here and on every peer the row syncs to.
    private static void EnrolSelf(SqliteStore store, HubIdentityInfo identity, HomeAssociation home, HubOptions options, IClock clock)
    {
        if (store.Device(home.AssociationId, identity.HubId) is not null)
        {
            return;
        }
        var device = Devices.New(identity.HubId, home.AssociationId, options.Name, Roles.Hub, identity.PublicKey, clock.Now, Devices.EnrolledBy.Setup, null, identity.HubId);
        store.UpsertDevice(home.AssociationId, device, DeviceKeys.Thumbprint(identity.PublicKey));
    }
}
