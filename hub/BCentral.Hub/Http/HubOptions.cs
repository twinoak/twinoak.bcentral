using System.Reflection;
using BCentral.Hub.Core.Config;

namespace BCentral.Hub.Http;

// Configuration by environment (deploy/README.md lists every variable). Read once at start; the
// tests set the same keys through the host configuration.
public sealed class HubOptions
{
    public const string RoleBox = "box";
    public const string RoleInternet = "internet";
    public const string ModeSetup = "setup";
    public const string ModeOperational = "operational";

    public string Role { get; init; } = RoleInternet;
    public string Mode { get; init; } = ModeOperational;
    public string Name { get; init; } = "hub";
    public string Domain { get; init; } = "bcentral.dk";
    // The origin the devices sign at login and the first entry of /auth/me's hubs.
    public string PublicUrl { get; init; } = "";
    public string Data { get; init; } = "data";
    public string? Contract { get; init; }
    public string? App { get; init; }
    public string? StaffPasswordHash { get; init; }
    public string? AdminPasswordHash { get; init; }
    public string? SetupPasswordHash { get; init; }
    public string? AssociationId { get; init; }
    public IReadOnlyList<string> TrustedProxies { get; init; } = [];
    public string? ImageVersion { get; init; }
    // How long POST /box/apply waits for the agent (the contract says 30 s; the tests shorten it).
    public TimeSpan ApplyTimeout { get; init; } = Limits.BoxApplyTimeout;
    // How long a staff invitation code lives (the contract says 5 minutes). The environment may
    // shorten it, never lengthen it: the e2e harness proves a code dies when its time is up
    // without waiting five minutes (P4-17).
    public TimeSpan InvitationLifetime { get; init; } = Limits.InvitationLifetime;
    // How many events the ring keeps (the contract says 10 000). A test knob (P5-04): the tests
    // shorten it to see the reset message of a stream that asks for an event the ring has dropped.
    public int EventRing { get; init; } = Limits.EventRing;
    // The tests turn this on: every JSON response is checked against the contract's schema.
    public bool CheckResponses { get; init; }

    public bool IsBox => Role == RoleBox;
    public bool IsSetup => Mode == ModeSetup;

    public static string HubVersion { get; } =
        typeof(HubOptions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public static HubOptions From(IConfiguration configuration)
    {
        var role = configuration["BCENTRAL_ROLE"] ?? RoleInternet;
        if (role is not (RoleBox or RoleInternet))
        {
            throw new ArgumentException("BCENTRAL_ROLE must be box or internet");
        }
        var mode = configuration["BCENTRAL_MODE"] ?? ModeOperational;
        if (mode is not (ModeSetup or ModeOperational))
        {
            throw new ArgumentException("BCENTRAL_MODE must be setup or operational");
        }
        if (mode == ModeSetup && role != RoleBox)
        {
            throw new ArgumentException("setup mode exists on a box only");
        }
        var domain = configuration["BCENTRAL_DOMAIN"] ?? "bcentral.dk";
        var name = configuration["BCENTRAL_NAME"] ?? (role == RoleBox ? "box" : "hub");
        var publicUrl = configuration["BCENTRAL_PUBLIC_URL"]
            ?? (role == RoleBox ? $"https://{name}.box.{domain}" : $"https://hub.{domain}");
        publicUrl = publicUrl.TrimEnd('/');
        if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("BCENTRAL_PUBLIC_URL must be an http(s) origin");
        }
        var proxies = (configuration["BCENTRAL_TRUSTED_PROXIES"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var applyTimeout = Limits.BoxApplyTimeout;
        if (configuration["BCENTRAL_APPLY_TIMEOUT_SECONDS"] is { } timeoutText)
        {
            if (!double.TryParse(timeoutText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            {
                throw new ArgumentException("BCENTRAL_APPLY_TIMEOUT_SECONDS must be a positive number");
            }
            applyTimeout = TimeSpan.FromSeconds(seconds);
        }
        var invitationLifetime = Limits.InvitationLifetime;
        if (configuration["BCENTRAL_INVITATION_LIFETIME_SECONDS"] is { } lifetimeText)
        {
            if (!int.TryParse(lifetimeText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var lifetime) || lifetime < 1 || lifetime > Limits.InvitationLifetime.TotalSeconds)
            {
                throw new ArgumentException($"BCENTRAL_INVITATION_LIFETIME_SECONDS must be a whole number of seconds from 1 to {Limits.InvitationLifetime.TotalSeconds}; the contract's lifetime can be shortened, never lengthened");
            }
            invitationLifetime = TimeSpan.FromSeconds(lifetime);
        }
        var eventRing = Limits.EventRing;
        if (configuration["BCENTRAL_EVENT_RING"] is { } ringText)
        {
            if (!int.TryParse(ringText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out eventRing) || eventRing < 1 || eventRing > Limits.EventRing)
            {
                throw new ArgumentException($"BCENTRAL_EVENT_RING must be a whole number from 1 to {Limits.EventRing}; the contract's ring can be shortened, never lengthened");
            }
        }
        return new HubOptions
        {
            Role = role,
            Mode = mode,
            Name = name,
            Domain = domain,
            PublicUrl = publicUrl,
            Data = configuration["BCENTRAL_DATA"] ?? "data",
            Contract = configuration[ContractLocator.EnvironmentVariable],
            App = configuration["BCENTRAL_APP"],
            StaffPasswordHash = Blank(configuration["BCENTRAL_STAFF_PASSWORD_HASH"]),
            AdminPasswordHash = Blank(configuration["BCENTRAL_ADMIN_PASSWORD_HASH"]),
            SetupPasswordHash = Blank(configuration["BCENTRAL_SETUP_PASSWORD_HASH"]),
            AssociationId = Blank(configuration["BCENTRAL_ASSOCIATION_ID"]),
            TrustedProxies = proxies,
            ImageVersion = Blank(configuration["BCENTRAL_IMAGE_VERSION"]),
            ApplyTimeout = applyTimeout,
            InvitationLifetime = invitationLifetime,
            EventRing = eventRing,
            CheckResponses = configuration["BCENTRAL_CHECK_RESPONSES"] == "1",
        };
    }

    private static string? Blank(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
