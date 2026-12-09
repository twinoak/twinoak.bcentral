using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using BCentral.Hub.Sync;

namespace BCentral.Hub.Peers;

// The box's session on one peer: the cookie of the hub-role login, kept between rounds. A 401
// logs in again once; a second refusal is the round's error (sync-protocol.md, "Client failover":
// "a 401 means log in again, once").
public sealed class PeerSession
{
    public PeerSession(string url, string loginDeviceId)
    {
        Url = url;
        LoginDeviceId = loginDeviceId;
    }

    public string Url { get; }
    // The device this hub is on the peer (Peering.LoginDeviceKey): its own hubId since P5-02.
    public string LoginDeviceId { get; }
    public string? Cookie { get; set; }
}

// One round between hubs (sync-protocol.md, "One round between hubs"), run by the box against
// one peer with its hub-role session:
//   1. GET /sync/summary on the peer;
//   2. pull the register, the devices and the incidents the box has not seen (`since` per shape,
//      per peer) and apply them by the newest-wins rule; then every device's entries above the
//      box's watermark for (peer, device), page by page, through the same union merge and
//      ownership rule as a push from a hub session;
//   3. push the devices, exchange the association data, then envelopes of up to 1000 entries of every
//      device the peer lacks or is behind on, in deviceSeq order, the first one carrying the
//      incidents and register entries newer than the push watermark.
// Every watermark lives in meta under peer.<peerId>.* and moves as soon as the page it stands
// for is stored, so a round that dies halfway leaves both stores valid and the next round
// finishes it. The round stops at the first step that fails and names that step's error code;
// what was stored before stays stored.
public sealed class PeerRound
{
    public sealed record Result(int Pulled, int Pushed, string? Error);

    private readonly SqliteStore store;
    private readonly OpenApiContract contract;
    private readonly EventBus events;
    private readonly RadioService radio;
    private readonly HubIdentityInfo hub;
    private readonly TimeProvider clock;
    private readonly ILogger logger;
    private readonly string associationId;
    private readonly string peerId;
    private readonly string peerHubId;
    private readonly string peerName;
    private readonly PeerSession session;
    private readonly HttpClient client;
    private readonly CancellationToken cancel;
    private int pulled;
    private int pushed;
    private bool registerChanged;

    public PeerRound(SqliteStore store, OpenApiContract contract, EventBus events, RadioService radio, HubIdentityInfo hub, TimeProvider clock, ILogger logger, string associationId, JsonObject peer, PeerSession session, HttpClient client, CancellationToken cancel)
    {
        this.store = store;
        this.contract = contract;
        this.events = events;
        this.radio = radio;
        this.hub = hub;
        this.clock = clock;
        this.logger = logger;
        this.associationId = associationId;
        peerId = Fields.RequireString(peer, "id");
        peerHubId = Fields.RequireString(peer, "hubId");
        peerName = Fields.RequireString(peer, "name");
        this.session = session;
        this.client = client;
        this.cancel = cancel;
    }

    // The meta keys of this peer's watermarks: since.<shape> (the newest updatedAt pulled),
    // seq.<deviceId> (the highest deviceSeq held from or confirmed at the peer), pushed.<shape>
    // (the newest updatedAt pushed).
    // refused.<deviceId> (P5-04) is the push's own watermark: "<deviceSeq>|<the peer's
    // devicesUpdatedAt when it refused>" — up to that deviceSeq the peer has said its last word
    // on the device's entries (device_revoked, hub_only, unknown_device), so they are not offered
    // again every minute. The word stands while the peer's device table stands: when the peer's
    // devicesUpdatedAt moves (a device arrived there, a row changed), the mark is void and the
    // tail is offered once more.
    public static string MetaKey(string peerId, string what)
    {
        return MetaPrefix(peerId) + what;
    }

    // Everything the hub keeps about one peer in meta (the watermarks above and the login device,
    // Peering.LoginDeviceKey) is under this prefix; DELETE /peers/{id} sweeps it.
    public static string MetaPrefix(string peerId)
    {
        return "peer." + peerId + ".";
    }

    // The reasons a peer will give again whenever the same entry is offered: nothing the box
    // sends changes them.
    private static bool IsLastWord(string? reason)
    {
        return reason is RejectReasons.DeviceRevoked or RejectReasons.HubOnly or RejectReasons.UnknownDevice;
    }

    // The deviceSeq up to which the peer's refusals of this device stand; 0 when there is no
    // mark or the peer's device table has changed since it was written.
    private long RefusedUpTo(string key, string peerDevicesStamp)
    {
        var mark = store.GetMeta(key);
        if (mark is null)
        {
            return 0;
        }
        var bar = mark.IndexOf('|', StringComparison.Ordinal);
        if (bar <= 0 || mark[(bar + 1)..] != peerDevicesStamp || !long.TryParse(mark[..bar], NumberStyles.None, CultureInfo.InvariantCulture, out var seq))
        {
            return 0;
        }
        return seq;
    }

    public async Task<Result> Run()
    {
        try
        {
            var error = await Steps();
            return new Result(pulled, pushed, error);
        }
        catch (Exception nonsense) when (nonsense is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            // The peer answered something that is not the contract's shape.
            logger.LogWarning("peer {Peer}: the answer could not be read: {Error}", peerName, nonsense.Message);
            return new Result(pulled, pushed, ErrorCodes.PeerUnreachable);
        }
        finally
        {
            if (registerChanged && associationId == radio.Journal.AssociationId)
            {
                // The companion's contact table follows the register (P4-05).
                radio.RegisterChangedExternally();
            }
        }
    }

    private async Task<string?> Steps()
    {
        var summary = await Call(cookie => PeerClient.Get(client, session.Url + "/sync/summary", cookie, cancel));
        if (!summary.Ok)
        {
            return summary.Error;
        }
        var peerSummary = summary.Json();

        // The mutable shapes first — register and devices before anything else, so a box
        // provisioned from the internet hub has the association's radios and knows every
        // device before its first entry arrives — then the incidents the entries refer to.
        var error = await PullShape("register", Fields.String(peerSummary, "registerUpdatedAt"), ApplyRegister);
        if (error is not null)
        {
            return error;
        }
        error = await PullShape("devices", Fields.String(peerSummary, "devicesUpdatedAt"), ApplyDevice);
        if (error is not null)
        {
            return error;
        }
        error = await PullShape("incidents", Fields.String(peerSummary, "incidentsUpdatedAt"), ApplyIncident);
        if (error is not null)
        {
            return error;
        }

        // Then the entries, per device, above the watermark for (peer, device). The box's own
        // entries are not pulled: the peer holds nothing of them the box did not push.
        var peerDevices = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var node in peerSummary["devices"]!.AsArray())
        {
            var watermark = (JsonObject)node!;
            peerDevices[Fields.RequireString(watermark, "deviceId")] = Fields.RequireInteger(watermark, "maxSeq");
        }
        // The peer's entries pass the same rules as a push from a hub session: the device must be
        // known here (the devices were pulled first), its signature must verify (P4-16) — against
        // the device's current key or any it had: a hub's entries are not held to a previous
        // key's validUntil (P5-10), the peer that took them from the client was.
        using var rule = new Ownership(new Session(associationId, peerHubId, Roles.Hub, peerName, "", clock.GetUtcNow()), store.AllDevices(associationId), store.Association(associationId)?.RequireSignatures ?? true, clock.GetUtcNow());
        foreach (var (deviceId, maxSeq) in peerDevices.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (deviceId == hub.HubId)
            {
                continue;
            }
            error = await PullEntries(deviceId, maxSeq, rule.Judge);
            if (error is not null)
            {
                return error;
            }
        }

        // The push: devices, the association data, then the entries with the mutable shapes.
        error = await PushDevices();
        if (error is not null)
        {
            return error;
        }
        error = await ExchangeAssociation();
        if (error is not null)
        {
            return error;
        }
        return await PushEntries(peerDevices, Fields.String(peerSummary, "devicesUpdatedAt") ?? "");
    }

    // --- the session -----------------------------------------------------------------------

    // One call with the hub-role session: logs in first when there is no cookie, and once more
    // on a 401; a login that fails is the call's error.
    private async Task<PeerClient.Answer> Call(Func<string, Task<PeerClient.Answer>> send)
    {
        if (session.Cookie is null)
        {
            var (cookie, loginError) = await PeerClient.Login(client, session.Url, session.LoginDeviceId, hub, clock, cancel);
            if (loginError is not null)
            {
                return new PeerClient.Answer(0, "", loginError);
            }
            session.Cookie = cookie;
        }
        var answer = await send(session.Cookie!);
        if (answer.Status != HttpStatusCode.Unauthorized)
        {
            return answer;
        }
        session.Cookie = null;
        var (again, againError) = await PeerClient.Login(client, session.Url, session.LoginDeviceId, hub, clock, cancel);
        if (againError is not null)
        {
            return new PeerClient.Answer(0, "", againError);
        }
        session.Cookie = again;
        return await send(again!);
    }

    // --- pull ------------------------------------------------------------------------------

    // One mutable shape, every page after the watermark; `apply` says whether the object was
    // taken (newer than what is held). Nothing is asked when the peer's newest updatedAt is not
    // after the watermark.
    private async Task<string?> PullShape(string name, string? peerNewest, Func<JsonObject, bool> apply)
    {
        var key = MetaKey(peerId, "since." + name);
        var since = store.GetMeta(key);
        if (peerNewest is null || (since is not null && !IsLater(peerNewest, since)))
        {
            return null;
        }
        string? cursor = null;
        do
        {
            var query = "?limit=" + Limits.PeerBatch.ToString(CultureInfo.InvariantCulture)
                + (since is null ? "" : "&since=" + Uri.EscapeDataString(since))
                + (cursor is null ? "" : "&next=" + Uri.EscapeDataString(cursor));
            var answer = await Call(cookie => PeerClient.Get(client, session.Url + "/sync/" + name + query, cookie, cancel));
            if (!answer.Ok)
            {
                return answer.Error;
            }
            var page = answer.Json();
            var newest = since;
            foreach (var node in page[name]!.AsArray())
            {
                if (node is not JsonObject obj)
                {
                    continue;
                }
                if (apply(obj))
                {
                    pulled++;
                }
                newest = LaterOf(newest, Fields.String(obj, "updatedAt"));
            }
            if (newest is not null && newest != since)
            {
                store.PutMeta(key, newest);
                since = newest;
            }
            cursor = Fields.String(page, "next");
        }
        while (cursor is not null);
        return null;
    }

    private bool ApplyRegister(JsonObject entry)
    {
        try
        {
            if (store.Transact(writer => writer.UpsertRegisterEntry(associationId, entry)) != UpsertOutcome.Accepted)
            {
                return false;
            }
        }
        catch (ValidationError invalid)
        {
            logger.LogWarning("peer {Peer}: a register entry was not valid at {Pointer}; skipped", peerName, invalid.Pointer);
            return false;
        }
        events.Publish(associationId, EventNames.Register, entry);
        registerChanged = true;
        return true;
    }

    private bool ApplyIncident(JsonObject incident)
    {
        UpsertOutcome outcome;
        try
        {
            outcome = store.Transact(writer => writer.UpsertIncident(associationId, incident));
        }
        catch (ValidationError invalid)
        {
            logger.LogWarning("peer {Peer}: an incident was not valid at {Pointer}; skipped", peerName, invalid.Pointer);
            return false;
        }
        if (outcome == UpsertOutcome.DrillChanged)
        {
            logger.LogWarning("peer {Peer}: incident {Id} flips the drill flag; refused", peerName, Fields.String(incident, "id"));
            return false;
        }
        if (outcome != UpsertOutcome.Accepted)
        {
            return false;
        }
        events.Publish(associationId, EventNames.Incident, incident);
        return true;
    }

    // The same rule as POST /sync/devices on the receiving side: the contract's shape, this
    // tenant only, newest updatedAt wins with `revoked` sticky.
    private bool ApplyDevice(JsonObject device)
    {
        var failure = contract.Check("Device", device);
        if (failure is not null)
        {
            logger.LogWarning("peer {Peer}: a device was not valid at {Pointer}; skipped", peerName, failure.Pointer);
            return false;
        }
        if (Fields.RequireString(device, "associationId") != associationId)
        {
            logger.LogWarning("peer {Peer}: a device of another association; skipped", peerName);
            return false;
        }
        var stored = Fields.Clone(device);
        stored.Remove("lastSeenAt");
        stored.Remove("sessions");
        if (store.UpsertDevice(associationId, stored, DeviceKeys.Thumbprint(Devices.PublicKey(stored))) != UpsertOutcome.Accepted)
        {
            return false;
        }
        if (Devices.IsRevoked(stored))
        {
            events.CloseStreamsOf(associationId, Fields.RequireString(stored, "deviceId"));
        }
        events.Publish(associationId, EventNames.Device, stored);
        return true;
    }

    // One device's entries above the watermark, page by page, each page stored before the
    // watermark moves.
    private async Task<string?> PullEntries(string deviceId, long peerMax, Func<JsonObject, string?> judge)
    {
        var key = MetaKey(peerId, "seq." + deviceId);
        var have = long.Parse(store.GetMeta(key) ?? "0", CultureInfo.InvariantCulture);
        while (have < peerMax)
        {
            var path = "/sync/since?device=" + deviceId + "&seq=" + have.ToString(CultureInfo.InvariantCulture) + "&limit=" + Limits.PeerBatch.ToString(CultureInfo.InvariantCulture);
            var answer = await Call(cookie => PeerClient.Get(client, session.Url + path, cookie, cancel));
            if (!answer.Ok)
            {
                return answer.Error;
            }
            var page = answer.Json();
            var entries = page["entries"]!.AsArray();
            if (entries.Count == 0)
            {
                break;
            }
            PushResult result;
            try
            {
                result = Union.Import(store, associationId, Envelope(entries.Select(e => (JsonObject)e!), [], []), judge);
            }
            catch (InvalidEnvelopeError)
            {
                return ErrorCodes.PeerUnreachable;
            }
            foreach (var entry in result.AcceptedEntries)
            {
                events.Publish(associationId, EventNames.Entry, entry);
            }
            pulled += result.AcceptedEntries.Count;
            NoteOldBox(deviceId, result.AcceptedEntries);
            foreach (var rejection in result.Rejected)
            {
                logger.LogWarning("peer {Peer}: entry {Id} of device {Device} refused: {Reason}", peerName, rejection.Id, deviceId, rejection.Reason);
            }
            have = Math.Max(have, Fields.RequireInteger((JsonObject)entries[^1]!, "deviceSeq"));
            store.PutMeta(key, have.ToString(CultureInfo.InvariantCulture));
            if (Fields.Integer(page, "nextSeq") is null)
            {
                break;
            }
        }
        return null;
    }

    // After a takeover (P5-12): an entry of the box this one took over from, written after the
    // takeover, means that box is still running somewhere — the portal warns (BoxStatus.takeover).
    private void NoteOldBox(string deviceId, IReadOnlyList<JsonObject> accepted)
    {
        if (accepted.Count == 0 || store.GetMeta(Box.Takeover.MetaPreviousHubId) != deviceId)
        {
            return;
        }
        var takenOverAt = store.GetMeta(Box.Takeover.MetaAt);
        if (takenOverAt is null || !Timestamps.TryParse(takenOverAt, out var at))
        {
            return;
        }
        foreach (var entry in accepted)
        {
            if (Timestamps.TryParse(Fields.String(entry, "timestamp") ?? "", out var written) && written > at)
            {
                store.PutMeta(Box.Takeover.MetaOldBoxSeenAt, Timestamps.Wire(clock.GetUtcNow()));
                logger.LogWarning("peer {Peer}: the box this one took over from ({Device}) wrote an entry after the takeover; it is still running and must be factory-reset", peerName, deviceId);
                return;
            }
        }
    }

    // --- push ------------------------------------------------------------------------------

    private async Task<string?> PushDevices()
    {
        var key = MetaKey(peerId, "pushed.devices");
        var since = store.GetMeta(key);
        var devices = store.AllDevices(associationId)
            .Select(row => row.Device)
            .Where(device => since is null || IsLater(Fields.RequireString(device, "updatedAt"), since))
            .OrderBy(device => Timestamps.Parse(Fields.RequireString(device, "updatedAt")))
            .ToList();
        if (devices.Count == 0)
        {
            return null;
        }
        var body = new JsonObject
        {
            ["hubId"] = hub.HubId,
            ["devices"] = new JsonArray(devices.Select(Fields.Clone).ToArray<JsonNode>()),
        };
        var answer = await Call(cookie => PeerClient.PostJson(client, session.Url + "/sync/devices", body, cookie, cancel));
        if (!answer.Ok)
        {
            return answer.Error;
        }
        var result = answer.Json();
        pushed += (int)Fields.RequireInteger(result, "accepted");
        LogRejections(result);
        store.PutMeta(key, Fields.RequireString(devices[^1], "updatedAt"));
        return null;
    }

    // The association data, both ways: ours goes out, the peer's answer is merged here
    // (PeerClient.TakeAssociation).
    private async Task<string?> ExchangeAssociation()
    {
        var body = AssociationSync.Body(store.Association(associationId));
        if (body is null)
        {
            return null;
        }
        var answer = await Call(cookie => PeerClient.PostJson(client, session.Url + "/sync/association", body, cookie, cancel));
        return PeerClient.TakeAssociation(answer, store, contract, associationId, peerHubId, clock, logger);
    }

    // Every device the peer lacks or is behind on, in deviceSeq order, up to 1000 entries per
    // envelope; the incidents and register entries newer than the push watermark ride in the
    // first envelope (one of their own when no entry is due). After an envelope with no refused
    // entry the watermark for (peer, device) is the box's own maxSeq: the peer now holds what
    // the box holds, so nothing of it is pulled back. An envelope the peer refused entries of
    // moves the refused-up-to mark instead (MetaKey): past a tail the peer will refuse again —
    // device_revoked, hub_only, unknown_device — and up to, not past, an entry refused for a
    // reason that may pass (a conflict, a signature), which is offered again next round.
    private async Task<string?> PushEntries(IReadOnlyDictionary<string, long> peerDevices, string peerDevicesStamp)
    {
        var incidentsKey = MetaKey(peerId, "pushed.incidents");
        var registerKey = MetaKey(peerId, "pushed.register");
        var incidents = NewerThan(store.AllIncidents(associationId), store.GetMeta(incidentsKey));
        var register = NewerThan(store.AllRegisterEntries(associationId), store.GetMeta(registerKey));
        var carried = false;

        foreach (var local in store.Summary(associationId).Devices.OrderBy(d => d.DeviceId, StringComparer.Ordinal))
        {
            var refusedKey = MetaKey(peerId, "refused." + local.DeviceId);
            var after = Math.Max(peerDevices.TryGetValue(local.DeviceId, out var peerMax) ? peerMax : 0, RefusedUpTo(refusedKey, peerDevicesStamp));
            if (local.MaxSeq <= after)
            {
                continue;
            }
            var key = MetaKey(peerId, "seq." + local.DeviceId);
            while (true)
            {
                var page = store.Since(associationId, local.DeviceId, after, Limits.PeerBatch);
                if (page is null || page.Entries.Count == 0)
                {
                    break;
                }
                var envelope = Envelope(page.Entries, carried ? [] : incidents, carried ? [] : register);
                carried = true;
                var answer = await Call(cookie => PeerClient.PostJson(client, session.Url + "/sync/entries", envelope, cookie, cancel));
                if (!answer.Ok)
                {
                    return answer.Error;
                }
                var result = answer.Json();
                pushed += (int)Fields.RequireInteger(result, "accepted");
                var refused = LogRejections(result);
                var last = Fields.RequireInteger(page.Entries[^1], "deviceSeq");
                if (refused.Count == 0)
                {
                    var held = long.Parse(store.GetMeta(key) ?? "0", CultureInfo.InvariantCulture);
                    store.PutMeta(key, Math.Max(held, last).ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    // In deviceSeq order: the mark stops short of the first entry whose refusal
                    // may pass, and is written only when a last-word refusal lies below it.
                    var upTo = last;
                    var lastWord = false;
                    foreach (var entry in page.Entries)
                    {
                        if (!refused.TryGetValue(Fields.RequireString(entry, "id"), out var reason))
                        {
                            continue;
                        }
                        if (!IsLastWord(reason))
                        {
                            upTo = Fields.RequireInteger(entry, "deviceSeq") - 1;
                            break;
                        }
                        lastWord = true;
                    }
                    if (lastWord && upTo > after)
                    {
                        store.PutMeta(refusedKey, upTo.ToString(CultureInfo.InvariantCulture) + "|" + peerDevicesStamp);
                        logger.LogInformation("peer {Peer}: its refusals of device {Device} stand up to deviceSeq {Seq}; not offered again while its device table is unchanged", peerName, local.DeviceId, upTo);
                    }
                    if (upTo < last)
                    {
                        // The rest of this device waits for the next round, from the entry that
                        // may pass.
                        break;
                    }
                }
                if (page.NextSeq is null)
                {
                    break;
                }
                after = page.NextSeq.Value;
            }
        }
        if (!carried && incidents.Count + register.Count > 0)
        {
            var answer = await Call(cookie => PeerClient.PostJson(client, session.Url + "/sync/entries", Envelope([], incidents, register), cookie, cancel));
            if (!answer.Ok)
            {
                return answer.Error;
            }
            var result = answer.Json();
            pushed += (int)Fields.RequireInteger(result, "accepted");
            LogRejections(result);
        }
        if (incidents.Count > 0)
        {
            store.PutMeta(incidentsKey, Fields.RequireString(incidents[^1], "updatedAt"));
        }
        if (register.Count > 0)
        {
            store.PutMeta(registerKey, Fields.RequireString(register[^1], "updatedAt"));
        }
        return null;
    }

    // Logs every refused object of a PushResult; returns the refused entries, id → reason.
    private Dictionary<string, string?> LogRejections(JsonObject result)
    {
        var refusedEntries = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var node in result["rejected"]!.AsArray())
        {
            var rejection = (JsonObject)node!;
            logger.LogWarning("peer {Peer} refused {Kind} {Id}: {Reason}", peerName, Fields.String(rejection, "kind"), Fields.String(rejection, "id"), Fields.String(rejection, "reason"));
            if (Fields.String(rejection, "kind") == RejectKinds.Entry && Fields.String(rejection, "id") is { } id)
            {
                refusedEntries[id] = Fields.String(rejection, "reason");
            }
        }
        return refusedEntries;
    }

    private JsonObject Envelope(IEnumerable<JsonObject> entries, IReadOnlyList<JsonObject> incidents, IReadOnlyList<JsonObject> register)
    {
        return new JsonObject
        {
            ["format"] = Envelopes.Format,
            ["version"] = Envelopes.Version,
            ["deviceId"] = hub.HubId,
            ["exportedAt"] = Timestamps.Wire(clock.GetUtcNow()),
            ["incidents"] = new JsonArray(incidents.Select(Fields.Clone).ToArray<JsonNode>()),
            ["register"] = new JsonArray(register.Select(Fields.Clone).ToArray<JsonNode>()),
            ["entries"] = new JsonArray(entries.Select(Fields.Clone).ToArray<JsonNode>()),
        };
    }

    // The objects with updatedAt after `since` (all of them when null), oldest first.
    private static List<JsonObject> NewerThan(IReadOnlyList<JsonObject> objects, string? since)
    {
        return objects
            .Where(obj => since is null || IsLater(Fields.RequireString(obj, "updatedAt"), since))
            .OrderBy(obj => Timestamps.Parse(Fields.RequireString(obj, "updatedAt")))
            .ToList();
    }

    private static bool IsLater(string a, string b)
    {
        return Timestamps.Parse(a) > Timestamps.Parse(b);
    }

    private static string? LaterOf(string? a, string? b)
    {
        if (a is null)
        {
            return b;
        }
        if (b is null)
        {
            return a;
        }
        return IsLater(b, a) ? b : a;
    }
}
