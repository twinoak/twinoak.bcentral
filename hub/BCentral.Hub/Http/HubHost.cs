using System.Net;
using BCentral.Hub.Auth;
using BCentral.Hub.Box;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;
using BCentral.Hub.Events;
using BCentral.Hub.Peers;
using BCentral.Hub.Radio;
using BCentral.Hub.Sync;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using IPNetwork = System.Net.IPNetwork;

namespace BCentral.Hub.Http;

// The server: services, the pipeline in the order the security rules need, the routes.
public static class HubHost
{
    // `configure` runs before anything is read from the configuration (the tests add their
    // settings, a TestServer and a log sink there); `clock` replaces the system clock. There is
    // one clock in the hub (P5-04): the TimeProvider the routes, the store's stamps, the radio and
    // the peer rounds all read, so a test that moves it moves everything.
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, TimeProvider? clock = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args });
        configure?.Invoke(builder);
        // The console log is the hub's own formatter (P5-38): one line per record, text from
        // outside escaped. Set after everything else has had its say, so no configuration key
        // brings the default formatter back.
        builder.Logging.AddConsoleFormatter<OneLineConsoleFormatter, ConsoleFormatterOptions>();
        builder.Services.PostConfigure<ConsoleLoggerOptions>(console => console.FormatterName = OneLineConsoleFormatter.FormatterName);
        var options = HubOptions.From(builder.Configuration);

        var validator = SchemaValidator.Load(options.Contract);
        var store = SqliteStore.OpenInDirectory(options.Data, validator);
        var contract = OpenApiContract.Load(options.Contract);
        clock ??= TimeProvider.System;
        var time = clock;
        var home = new HomeAssociation(store.HomeAssociationId(options.AssociationId), store.FormerAssociationIds());
        store.EnsureAssociation(home.AssociationId, options.StaffPasswordHash, options.AdminPasswordHash, clock.GetUtcNow());
        var identity = new HubIdentityInfo(store, options);
        EnrolSelf(store, identity, home, options, clock);
        var appDirectory = StaticApp.Locate(options);
        var radioOptions = RadioOptions.FromEnvironment(key => builder.Configuration[key]);
        // The host's time source: unknown until the box agent's status.json says otherwise (P4-15)
        // or, on the internet hub, until the kernel says the host's clock is synchronised (P5-04).
        var hostClock = new HostClock();

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(validator);
        builder.Services.AddSingleton(contract);
        builder.Services.AddSingleton(time);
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
        builder.Services.TryAddSingleton<AdoptionSteps>();
        builder.Services.AddSingleton<Presence>();
        builder.Services.AddHttpClient(PeerRoutes.HttpClientName);
        builder.Services.AddCors();
        // The radio (P4-04, P4-05): the supervisor owns the link, the service is the single writer
        // of radio facts; both are hosted and stop with the server. Without BCENTRAL_RADIO they
        // say so once and do nothing.
        builder.Services.AddSingleton(radioOptions);
        builder.Services.AddSingleton(hostClock);
        builder.Services.AddSingleton(sp => new RadioSupervisor(radioOptions, sp.GetRequiredService<ILogger<RadioSupervisor>>(), time, hostClock: hostClock));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RadioSupervisor>());
        builder.Services.AddSingleton(sp => new RadioService(sp.GetRequiredService<RadioSupervisor>(), store, () => home.AssociationId, radioOptions, time, hostClock, sp.GetRequiredService<ILogger<RadioService>>()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RadioService>());
        builder.Services.AddSingleton<RadioFanout>();
        // The box portal (P4-09): the files shared with the agent, the merged status, and the
        // watcher that turns the agent's status.json into the `box` event (a box only) and reads
        // the host's time source off it (P4-15); the companion's clock readings go the other way,
        // into a file the agent feeds to chrony.
        builder.Services.AddSingleton<BoxFiles>();
        builder.Services.AddSingleton<LastApplyAnswer>();
        builder.Services.AddSingleton<BoxStatusReader>();
        builder.Services.AddSingleton<JournalVerifications>();
        builder.Services.AddHostedService<BoxStatusWatcher>();
        builder.Services.AddSingleton<CompanionClockWriter>();
        // The internet hub's clockTrust follows its host's NTP state (P5-04); the tests register
        // their own probe before this line is reached.
        builder.Services.TryAddSingleton(new HostSyncProbe(KernelClock.Synchronised));
        builder.Services.AddHostedService<HostSyncWatcher>();
        // Peer sync (P4-12): on a box, a round with the internet hub every 60 s while the agent
        // says the uplink is up; the route /peers/{id}/sync-now asks the same service.
        builder.Services.AddSingleton<PeerSyncService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<PeerSyncService>());

        var app = builder.Build();
        var peers = app.Services.GetRequiredService<PeerDirectory>();
        var limits = app.Services.GetRequiredService<RateLimits>();
        // Subscribes the radio's writes to /events, and the companion clock's readings to the
        // agent's file, before anything can happen on the radio.
        app.Services.GetRequiredService<RadioFanout>();
        app.Services.GetRequiredService<CompanionClockWriter>();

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
        StoreBusy.Use(app);
        RequestGuard.Use(app, limits, clock);
        SetupGate.Use(app, options);
        if (appDirectory is not null)
        {
            StaticApp.UseFiles(app, options, appDirectory);
        }
        app.UseRouting();
        // The allowed origins are the paired hubs' and this hub's own (P5-01): a browser sends
        // `Origin` on every same-origin POST, and an origin the policy does not know is logged as
        // "CORS policy execution failed" — once per request, for the app's own calls. Admitting
        // the hub's own public origin (the one its devices sign at login) says nothing to anyone
        // else: the allowance names that origin only.
        var ownOrigin = options.PublicUrl.TrimEnd('/');
        app.UseCors(policy => policy
            .SetIsOriginAllowed(origin => peers.IsAllowedOrigin(origin) || (ownOrigin.Length > 0 && string.Equals(origin.TrimEnd('/'), ownOrigin, StringComparison.Ordinal)))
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

        app.Logger.LogInformation("bcentral hub {Version} as {Role} ({Mode}) for association {Association}, data {Data}, app {App}, radio {Radio}",
            HubOptions.HubVersion, options.Role, options.Mode, home.AssociationId, Path.GetFullPath(options.Data), appDirectory ?? "(none)", radioOptions.Endpoint?.ToString() ?? "none");
        return app;
    }

    // The hub is a device of role hub in its home association from the first start, so its own
    // entries (P4-05) pass the ownership rule here and on every peer the row syncs to.
    private static void EnrolSelf(SqliteStore store, HubIdentityInfo identity, HomeAssociation home, HubOptions options, TimeProvider clock)
    {
        if (store.Device(home.AssociationId, identity.HubId) is not null)
        {
            return;
        }
        var device = Devices.New(identity.HubId, home.AssociationId, options.Name, Roles.Hub, identity.PublicKey, clock.GetUtcNow(), Devices.EnrolledBy.Setup, null, identity.HubId);
        store.UpsertDevice(home.AssociationId, device, DeviceKeys.Thumbprint(identity.PublicKey));
    }
}
