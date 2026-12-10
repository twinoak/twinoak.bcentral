using System.Globalization;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Http;

// The contract's error codes, spelled once (sync-api.openapi.yaml, the route descriptions and
// sync-protocol.md, "Errors and limits").
public static class ErrorCodes
{
    public const string InvalidBody = "invalid_body";
    public const string InvalidField = "invalid_field";
    public const string SessionRequired = "session_required";
    public const string SessionExpired = "session_expired";
    public const string DeviceRevoked = "device_revoked";
    public const string DeviceNotEnrolled = "device_not_enrolled";
    public const string PasswordRequired = "password_required";
    public const string BadPassword = "bad_password";
    public const string BadSignature = "bad_signature";
    public const string BadNonce = "bad_nonce";
    public const string StaleTime = "stale_time";
    public const string BadCode = "bad_code";
    public const string CodeUsed = "code_used";
    public const string CodeExpired = "code_expired";
    public const string RoleNotClaimable = "role_not_claimable";
    // P5-10: a re-enrolment with an invitation that was not minted for the device it names.
    public const string CodeNotForDevice = "code_not_for_device";
    public const string PublicKeyInUse = "public_key_in_use";
    public const string PresenceRequired = "presence_required";
    public const string CsrfHeaderMissing = "csrf_header_missing";
    public const string AdminRoleRequired = "admin_role_required";
    public const string HubRoleRequired = "hub_role_required";
    public const string StaffRoleRequired = "staff_role_required";
    public const string NotFound = "not_found";
    public const string BodyTooLarge = "body_too_large";
    public const string RateLimited = "rate_limited";
    public const string LockedOut = "locked_out";
    public const string InvitationsPaused = "invitations_paused";
    public const string NotABox = "not_a_box";
    public const string NotImplemented = "not_implemented";
    public const string PeerUnreachable = "peer_unreachable";
    public const string AlreadyPaired = "already_paired";
    public const string SyncRunning = "sync_running";
    public const string UplinkDown = "uplink_down";
    // The internet hub initiates no round (in the contract since P5-02).
    public const string NotInitiator = "not_initiator";
    // P5-02: the peer's identity names another association than this box's.
    public const string AssociationMismatch = "association_mismatch";
    public const string ApplyRunning = "apply_running";
    // P4-18: a certificate renewal the agent has not taken yet, and a pairing code minted for
    // another box name.
    public const string RenewalRunning = "renewal_running";
    public const string NameMismatch = "name_mismatch";
    public const string AgentTimeout = "agent_timeout";
    // P5-11, the box's updates: an install under way, an operation open without the typed
    // confirmation, a release this box cannot install, and no uplink to GitHub.
    public const string UpdateRunning = "update_running";
    public const string OperationOpen = "operation_open";
    public const string CannotInstall = "cannot_install";
    public const string NoUplink = "no_uplink";
    // P5-12, backups to the USB stick: no adopted stick is plugged in, a backup or a stick
    // request is under way, the box has no backup key, the agent refused the stick (another
    // box's, not usable), the agent refused the takeover (the message names the file).
    public const string NoStick = "no_stick";
    public const string BackupRunning = "backup_running";
    public const string NoBackupKey = "no_backup_key";
    public const string StickRefused = "stick_refused";
    public const string TakeoverRefused = "takeover_refused";
    public const string SetupMode = "setup_mode";
    public const string NoRadioHere = "no_radio_here";
    public const string StoreUnavailable = "store_unavailable";
    public const string ContractViolation = "contract_violation";
}

// The one error body: {code, message, details?}, with Retry-After on a 429. Nothing in a message
// says what exists in another tenant: messages are fixed English sentences about this request.
public sealed class ErrorResult : IResult
{
    public ErrorResult(int status, string code, string message, JsonObject? details = null, int? retryAfterSeconds = null)
    {
        Status = status;
        Code = code;
        Message = message;
        Details = details;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public int Status { get; }
    public string Code { get; }
    public string Message { get; }
    public JsonObject? Details { get; }
    public int? RetryAfterSeconds { get; }

    public JsonObject Body()
    {
        var body = new JsonObject { ["code"] = Code, ["message"] = Message };
        var details = Details;
        if (RetryAfterSeconds is not null)
        {
            details ??= new JsonObject();
            details["retryAfterSeconds"] = RetryAfterSeconds.Value;
        }
        if (details is not null)
        {
            body["details"] = details;
        }
        return body;
    }

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = Status;
        if (RetryAfterSeconds is not null)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture);
        }
        await Wire.Write(httpContext, Body());
    }
}

public static class Errors
{
    public static ErrorResult InvalidBody(string pointer, string message)
    {
        return new ErrorResult(400, ErrorCodes.InvalidBody, message, new JsonObject { ["pointer"] = pointer });
    }

    public static ErrorResult Unauthorized(string code, string message)
    {
        return new ErrorResult(401, code, message);
    }

    public static ErrorResult Forbidden(string code, string message)
    {
        return new ErrorResult(403, code, message);
    }

    public static ErrorResult NotFound()
    {
        return new ErrorResult(404, ErrorCodes.NotFound, "No such id in this association.");
    }

    public static ErrorResult Conflict(string code, string message, JsonObject? details = null)
    {
        return new ErrorResult(409, code, message, details);
    }

    public static ErrorResult Gone(string code, string message)
    {
        return new ErrorResult(410, code, message);
    }

    public static ErrorResult TooLarge(int max)
    {
        return new ErrorResult(413, ErrorCodes.BodyTooLarge, "The body is larger than this route accepts.", new JsonObject { ["max"] = max });
    }

    public static ErrorResult TooMany(string code, string message, int retryAfterSeconds)
    {
        return new ErrorResult(429, code, message, null, Math.Max(1, retryAfterSeconds));
    }

    public static ErrorResult NotABox()
    {
        return new ErrorResult(501, ErrorCodes.NotABox, "This hub's role is internet; the box routes are served by a box.");
    }

    public static ErrorResult NotImplemented(string what)
    {
        return new ErrorResult(501, ErrorCodes.NotImplemented, $"Not in this build: {what}.");
    }

    // A write that did not get its turn within the store's wait (P5-26); it stored nothing.
    public static ErrorResult StoreUnavailable()
    {
        return new ErrorResult(503, ErrorCodes.StoreUnavailable, "The store is busy. Send the request again.", null, Limits.StoreRetryAfterSeconds);
    }

    public static ErrorResult SetupMode()
    {
        return new ErrorResult(503, ErrorCodes.SetupMode, "This route is not served while the box is in setup mode.");
    }

    public static ErrorResult NoRadioHere(string? radioHubUrl)
    {
        var details = radioHubUrl is null ? null : new JsonObject { ["radioHubUrl"] = radioHubUrl };
        return new ErrorResult(503, ErrorCodes.NoRadioHere, "This hub has no radio.", details);
    }
}

// JSON on the wire, compact and unescaped, as the store keeps it (Fields.Compact). Not named
// Json: the JsonSchema.Net package's root namespace is Json and would be shadowed (P4-02).
public static class Wire
{
    public static async Task Write(HttpContext context, JsonNode body, int? status = null)
    {
        if (status is not null)
        {
            context.Response.StatusCode = status.Value;
        }
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(Fields.Serialize(body), context.RequestAborted);
    }

    public static IResult Ok(JsonNode body, int status = 200)
    {
        return new JsonResult(body, status);
    }

    private sealed class JsonResult : IResult
    {
        private readonly JsonNode body;
        private readonly int status;

        public JsonResult(JsonNode body, int status)
        {
            this.body = body;
            this.status = status;
        }

        public Task ExecuteAsync(HttpContext httpContext)
        {
            return Write(httpContext, body, status);
        }
    }
}
