using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Peers;

// This hub as a client of a peer (P4-11; P4-12's round builds on it): the challenge-response
// login with the hub's own key — role hub, no password — and the calls a box makes with that
// session. Every method returns the error code of the step that failed, or null.
public static class PeerClient
{
    // Logs in on `url` as the device this hub is on the peer (Peering.LoginDeviceKey: its own
    // hubId since P5-02). The signed origin is the peer's public origin, which is the url the box paired with.
    public static Task<(string? Cookie, string? Error)> Login(HttpClient client, string url, string loginDeviceId, HubIdentityInfo hub, TimeProvider clock, CancellationToken cancel)
    {
        return Login(client, url, loginDeviceId, hub.Key, clock, cancel);
    }

    // The same login with a given key (P5-12: a spare box logs in once as the box it took over
    // from, with that box's key, to announce itself as the successor).
    public static async Task<(string? Cookie, string? Error)> Login(HttpClient client, string url, string loginDeviceId, System.Security.Cryptography.ECDsa key, TimeProvider clock, CancellationToken cancel)
    {
        try
        {
            using var challenge = await client.GetAsync(new Uri(url + "/auth/challenge"), cancel);
            if (!challenge.IsSuccessStatusCode)
            {
                return (null, ErrorCodes.PeerUnreachable);
            }
            var nonce = Fields.RequireString(Fields.ParseObject(await challenge.Content.ReadAsStringAsync(cancel)), "nonce");
            var unixTime = clock.GetUtcNow().ToUnixTimeSeconds();
            var body = new JsonObject
            {
                ["deviceId"] = loginDeviceId,
                ["unixTime"] = unixTime,
                ["nonce"] = nonce,
                ["signature"] = DeviceKeys.Sign(key, DeviceKeys.LoginMessage(nonce, url, unixTime)),
            };
            using var login = await Post(client, url + "/auth/login", body, null, cancel);
            if (login.StatusCode != HttpStatusCode.OK)
            {
                return (null, await ErrorCode(login, cancel));
            }
            var cookie = login.Headers.TryGetValues("Set-Cookie", out var values)
                ? values.Select(v => v.Split(';')[0]).FirstOrDefault(v => v.StartsWith(Sessions.CookieName + "=", StringComparison.Ordinal))
                : null;
            return cookie is null ? (null, ErrorCodes.PeerUnreachable) : (cookie, null);
        }
        catch (Exception reached) when (reached is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return (null, ErrorCodes.PeerUnreachable);
        }
    }

    // The association data exchanged with a peer (POST /sync/association, P5-02): this hub's
    // version goes out — the two hashes as stored, never a password, and requireSignatures — the
    // peer keeps the newest and answers with what it holds, and the answer is merged here by the
    // same rule (AssociationSync), so a password changed on the peer arrives too. A hub that
    // holds no hash for a role has nothing to send and sends nothing (the caller asks
    // AssociationSync.Body first). This is the second half: `answer` is the peer's answer to the
    // POST; it must have the contract's shape or it is the peer answering nonsense.
    public static string? TakeAssociation(Answer answer, SqliteStore store, OpenApiContract contract, string associationId, string peerHubId, TimeProvider clock, ILogger logger)
    {
        if (!answer.Ok)
        {
            return answer.Error;
        }
        JsonObject theirs;
        try
        {
            theirs = answer.Json();
        }
        catch (JsonException)
        {
            return ErrorCodes.PeerUnreachable;
        }
        if (contract.Check("AssociationData", theirs) is not null)
        {
            return ErrorCodes.PeerUnreachable;
        }
        var outcome = Sync.AssociationSync.Take(store, associationId, theirs);
        if (outcome.Taken)
        {
            foreach (var role in outcome.RolesLoggedOut)
            {
                store.AppendAudit(associationId, AuditEvents.PasswordChanged, clock.GetUtcNow(), peerHubId, role: role, detail: "synced from peer " + peerHubId);
            }
            logger.LogInformation("association data taken from peer {Peer}: {Roles} changed", peerHubId, outcome.RolesLoggedOut.Count == 0 ? "no password" : string.Join(" and ", outcome.RolesLoggedOut));
        }
        return null;
    }

    // One answer of the peer: the status, the body as text, and the error code of a refusal —
    // the body's `code`, or peer_unreachable when the peer did not answer or answered nonsense.
    public sealed record Answer(HttpStatusCode Status, string Body, string? Error)
    {
        public bool Ok => Error is null;

        public JsonObject Json()
        {
            return Fields.ParseObject(Body);
        }
    }

    // GET with the hub-role session (P4-12's round).
    public static async Task<Answer> Get(HttpClient client, string url, string cookie, CancellationToken cancel)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
            request.Headers.Add("Cookie", cookie);
            using var response = await client.SendAsync(request, cancel);
            return await Read(response, cancel);
        }
        catch (Exception reached) when (reached is HttpRequestException or TaskCanceledException)
        {
            return new Answer(0, "", ErrorCodes.PeerUnreachable);
        }
    }

    // POST a JSON body with the hub-role session and the CSRF header.
    public static async Task<Answer> PostJson(HttpClient client, string url, JsonNode body, string cookie, CancellationToken cancel)
    {
        try
        {
            using var response = await Post(client, url, body, cookie, cancel);
            return await Read(response, cancel);
        }
        catch (Exception reached) when (reached is HttpRequestException or TaskCanceledException)
        {
            return new Answer(0, "", ErrorCodes.PeerUnreachable);
        }
    }

    private static async Task<Answer> Read(HttpResponseMessage response, CancellationToken cancel)
    {
        var text = await response.Content.ReadAsStringAsync(cancel);
        if (response.IsSuccessStatusCode)
        {
            return new Answer(response.StatusCode, text, null);
        }
        return new Answer(response.StatusCode, text, await ErrorCode(response, cancel, text));
    }

    // The SyncOutcome shape of a peer row (sync-api.openapi.yaml, SyncOutcome).
    public static JsonObject Outcome(DateTimeOffset at, int pulled, int pushed, string? error)
    {
        return new JsonObject
        {
            ["at"] = Timestamps.Wire(at),
            ["ok"] = error is null,
            ["pulled"] = pulled,
            ["pushed"] = pushed,
            ["error"] = error,
        };
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string url, JsonNode body, string? cookie, CancellationToken cancel)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url));
        request.Headers.Add(ContractRouteExtensions.CsrfHeader, "1");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }
        request.Content = new StringContent(Fields.Serialize(body), Encoding.UTF8, "application/json");
        return client.SendAsync(request, cancel);
    }

    private static async Task<string> ErrorCode(HttpResponseMessage response, CancellationToken cancel, string? text = null)
    {
        try
        {
            return Fields.String(Fields.ParseObject(text ?? await response.Content.ReadAsStringAsync(cancel)), "code") ?? ErrorCodes.PeerUnreachable;
        }
        catch (JsonException)
        {
            return ErrorCodes.PeerUnreachable;
        }
    }
}
