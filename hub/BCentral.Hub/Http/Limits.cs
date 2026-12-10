namespace BCentral.Hub.Http;

// Every number the hub enforces, in one place (sync-protocol.md, docs/security.md, the task).
public static class Limits
{
    // Request bodies: 1 MiB on /sync/entries, 16 KiB elsewhere → 413; JSON nesting 32.
    public const int EntriesBodyBytes = 1024 * 1024;
    public const int DefaultBodyBytes = 16 * 1024;
    public const int JsonDepth = 32;

    // Pages.
    public const int DefaultPageSize = 500;
    public const int MaxPageSize = 1000;

    // Auth.
    public static readonly TimeSpan NonceLifetime = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);
    public static readonly TimeSpan SessionSlideEvery = TimeSpan.FromHours(1);
    public static readonly TimeSpan SetupSessionLifetime = TimeSpan.FromHours(2);
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan PairingLifetime = TimeSpan.FromHours(24);
    public const int InvitationWrongGuessesAllowed = 5;
    public const int InvitationGuessesBeforePause = 10;
    public static readonly TimeSpan InvitationGuessWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan InvitationPause = TimeSpan.FromMinutes(15);
    // Open invitation codes at any moment (P5-02): per minting device, per association.
    public const int OpenInvitationsPerDevice = 3;
    public const int OpenInvitationsPerAssociation = 10;
    public const int Pbkdf2Iterations = 600_000;

    // Rate limits and lockout (docs/security.md: per device, per IP).
    // A household behind one address logging ten devices in is 20 auth requests. Per IP in
    // RequestGuard, before any route; per device in Guard, once the session is known (P5-04):
    // twice the per-IP number, so a device alone on its address meets the per-IP limit first and
    // the per-device one is what stops a device that spreads its requests over addresses.
    public const int AuthRequestsPerIp = 120;
    public const int RequestsPerIp = 600;
    public const int RequestsPerDevice = 1200;
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    public const int LoginFailuresPerDevice = 5;
    public const int LoginFailuresPerIp = 20;
    public static readonly TimeSpan LockoutWindow = TimeSpan.FromMinutes(15);

    // Events.
    public const int StreamsPerDevice = 3;
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);
    public const int EventRing = 10_000;
    public const int ReplayPage = 500;

    // The box agent (P4-09): how long POST /box/apply waits for the agent's result, how often it
    // looks, and how often the hub reads status.json for the `box` event.
    public static readonly TimeSpan BoxApplyTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan BoxApplyPoll = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan BoxStatusPoll = TimeSpan.FromSeconds(2);
    // How often the internet hub asks its host whether the clock is synchronised (P5-04).
    public static readonly TimeSpan HostSyncPoll = TimeSpan.FromSeconds(2);

    // Peer sync (P4-12; sync-protocol.md, "One round between hubs"): a round every 60 s while
    // the box's uplink is up, the uplink flag and the schedule looked at every tick, up to 1000
    // entries per envelope, 10 s per request as for every client of a hub.
    public static readonly TimeSpan PeerSyncInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PeerSyncTick = TimeSpan.FromSeconds(1);
    public const int PeerBatch = 1000;
    public static readonly TimeSpan PeerRequestTimeout = TimeSpan.FromSeconds(10);

    // 503 store_unavailable (P5-26): Retry-After is the store's own wait — by then every writer
    // that stood ahead of the refused one has had its turn or its own refusal.
    public const int StoreRetryAfterSeconds = Core.Store.SqliteStore.BusyTimeoutSeconds;

    // CORS preflight cache.
    public static readonly TimeSpan PreflightMaxAge = TimeSpan.FromHours(1);

    // HSTS.
    public const int HstsMaxAgeSeconds = 31_536_000;
}
