using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.Http;

namespace BCentral.Hub.Peers;

// The peers' public origins, for CORS and the CSP's connect-src: read once, refreshed on change.
public sealed class PeerDirectory
{
    private readonly SqliteStore store;
    private readonly object gate = new();
    private IReadOnlyList<string>? origins;

    public PeerDirectory(SqliteStore store)
    {
        this.store = store;
    }

    public IReadOnlyList<string> Origins()
    {
        lock (gate)
        {
            origins ??= store.PeerUrlsAnyTenant().Select(u => u.TrimEnd('/')).Distinct(StringComparer.Ordinal).ToList();
            return origins;
        }
    }

    public bool IsAllowedOrigin(string origin)
    {
        return Origins().Contains(origin.TrimEnd('/'), StringComparer.Ordinal);
    }

    public void Invalidate()
    {
        lock (gate)
        {
            origins = null;
        }
    }
}

// The Peer shape (sync-api.openapi.yaml, Peer) and the pairing call a box makes.
public static class Peering
{
    public static JsonObject NewPeer(string url, string hubId, string name, string role, JsonObject publicKey, DateTimeOffset now)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["url"] = url,
            ["hubId"] = hubId,
            ["name"] = name,
            ["role"] = role,
            ["publicKey"] = Fields.Clone(publicKey),
            ["pairedAt"] = Timestamps.Wire(now),
            ["lastAttempt"] = null,
            ["lastSuccessAt"] = null,
            ["syncing"] = false,
            ["updatedAt"] = Timestamps.Wire(now),
        };
    }

    // The meta key under which the box keeps the device it logs in as on a peer (P4-12 reads
    // it): the box's own hubId since P5-02, as the peer's enrolment answered it.
    public static string LoginDeviceKey(string peerId)
    {
        return "peer." + peerId + ".loginDeviceId";
    }
}

// /peers: list, pair, remove, sync-now (the scheduler is PeerSyncService, P4-12).
public static class PeerRoutes
{
    public const string HttpClientName = "peer";

    public static void Map(WebApplication app)
    {
        app.MapGet("/peers", List)
            .Operation("listPeers", [(200, "Peer[]"), (401, "Error"), (503, "Error")]);
        app.MapPost("/peers/pair", Pair)
            .Operation("pairPeer", [(201, "Peer"), (400, "Error"), (401, "Error"), (403, "Error"), (409, "Error"), (410, "Error"), (502, "Error"), (503, "Error")], body: "PairRequest");
        app.MapPost("/peers/pair/preview", Preview)
            .Operation("previewPairing", [(200, "PairPreview"), (400, "Error"), (401, "Error"), (403, "Error"), (502, "Error"), (503, "Error")], body: "PairPreviewRequest");
        app.MapDelete("/peers/{peerId}", Remove)
            .Operation("removePeer", [(204, null), (401, "Error"), (403, "Error"), (404, "Error"), (503, "Error")]);
        app.MapPost("/peers/{peerId}/sync-now", SyncNow)
            .Operation("syncPeerNow", [(202, "Peer"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (503, "Error")]);
        Succession.Map(app);
    }

    private static IResult List(HttpContext context, SqliteStore store)
    {
        var (session, error) = Guard.StaffOrAdmin(context);
        if (error is not null)
        {
            return error;
        }
        var peers = store.Peers(session!.AssociationId).OrderBy(p => Fields.RequireString(p, "pairedAt"), StringComparer.Ordinal);
        return Wire.Ok(new JsonArray(peers.Select(p => (JsonNode)p).ToArray()));
    }

    // The peer's identity document, or the 502 that says why there is none.
    private static async Task<(JsonObject? Identity, IResult? Error)> ReadIdentity(HttpClient client, string url, OpenApiContract contract, CancellationToken cancel)
    {
        try
        {
            using var identityResponse = await client.GetAsync(new Uri(url + "/.well-known/bcentral-hub.json"), cancel);
            if (!identityResponse.IsSuccessStatusCode)
            {
                return (null, new ErrorResult(502, ErrorCodes.PeerUnreachable, "The peer did not answer with its identity."));
            }
            var identity = Fields.ParseObject(await identityResponse.Content.ReadAsStringAsync(cancel));
            if (contract.Check("HubIdentity", identity) is not null)
            {
                return (null, new ErrorResult(502, ErrorCodes.PeerUnreachable, "The peer answered without a valid identity."));
            }
            return (identity, null);
        }
        catch (Exception reached) when (reached is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (null, new ErrorResult(502, ErrorCodes.PeerUnreachable, "The peer did not answer."));
        }
    }

    // What a pairing with `url` would do to this box's association id (P5-15), before a code is
    // typed: the peer's identity is read as the pairing reads it and nothing is changed. The
    // portal's pairing card shows the two ids when they differ, with what will happen.
    private static async Task<IResult> Preview(HttpContext context, SqliteStore store, OpenApiContract contract, HubOptions options, HomeAssociation home, IHttpClientFactory clients)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "PairPreviewRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var url = Fields.RequireString(body!, "url").TrimEnd('/');
        using var client = clients.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(10);
        var (identity, identityError) = await ReadIdentity(client, url, contract, context.RequestAborted);
        if (identityError is not null)
        {
            return identityError;
        }
        var ours = session!.AssociationId;
        var peerHubId = Fields.RequireString(identity!, "hubId");
        return Wire.Ok(new JsonObject
        {
            ["hubId"] = peerHubId,
            ["name"] = Fields.RequireString(identity!, "name"),
            ["role"] = Fields.RequireString(identity!, "hubRole"),
            ["ours"] = ours,
            ["theirs"] = Fields.RequireString(identity!, "associationId"),
            ["adoptable"] = MayAdopt(options, home, ours) && store.CountJournal(ours).Empty,
            ["alreadyPaired"] = store.PeerByHubId(ours, peerHubId) is not null,
        });
    }

    // Only a box re-keys itself, and only its home association (the one its store's identity row
    // names); whether it holds a journal is the store's question.
    private static bool MayAdopt(HubOptions options, HomeAssociation home, string associationId)
    {
        return options.Role == HubOptions.RoleBox && associationId == home.AssociationId;
    }

    // The box side: read the peer's identity, take its association id when this box holds no
    // journal (P5-15), enrol our key there with the code, keep the row.
    private static async Task<IResult> Pair(
        HttpContext context,
        SqliteStore store,
        OpenApiContract contract,
        HubIdentityInfo hub,
        HubOptions options,
        PeerDirectory peers,
        EventBus events,
        Audit audit,
        HomeAssociation home,
        AdoptionSteps adoption,
        IHttpClientFactory clients,
        TimeProvider clock,
        ILogger<PeerSyncService> logger)
    {
        var (session, error) = Guard.AdminOrSetup(context);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "PairRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var url = Fields.RequireString(body!, "url").TrimEnd('/');
        var code = Fields.RequireString(body!, "code");
        var associationId = session!.AssociationId;

        using var client = clients.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(10);
        var (read, identityError) = await ReadIdentity(client, url, contract, context.RequestAborted);
        if (identityError is not null)
        {
            return identityError;
        }
        var identity = read!;
        var peerHubId = Fields.RequireString(identity, "hubId");
        if (store.PeerByHubId(associationId, peerHubId) is not null)
        {
            return Errors.Conflict(ErrorCodes.AlreadyPaired, "Already paired with that hub.");
        }
        var theirs = Fields.RequireString(identity, "associationId");
        var adopted = false;
        if (theirs != associationId)
        {
            // Two hubs of different associations share nothing: every later round would refuse
            // every object (P4-12 found it a minute after the pairing). The internet hub's
            // association is the one that stays (P5-15): a box that holds no entry, no incident
            // and no register row takes its id here, in one transaction, before the code is
            // spent and before anything of this box is sent; a box with a journal is refused
            // with both ids. Nothing else decides.
            var outcome = MayAdopt(options, home, associationId)
                ? store.AdoptAssociation(associationId, theirs, clock.GetUtcNow(), session.IsSetup ? null : session.DeviceId, Audit.ClientIp(context), adoption.Step)
                : new AdoptionOutcome(false, store.CountJournal(associationId));
            if (!outcome.Adopted)
            {
                return Errors.Conflict(ErrorCodes.AssociationMismatch, "The peer serves another association than this box, and this box holds a journal: it keeps its own.", new JsonObject
                {
                    ["reason"] = "box_not_empty",
                    ["ours"] = associationId,
                    ["theirs"] = theirs,
                    ["adoptable"] = false,
                });
            }
            // The store is re-keyed: the one holder of the id follows before anything else reads
            // it, and the streams opened under the old id close — their clients come back with
            // the cookie they hold, which the holder maps, and read the hub again.
            home.Adopt(theirs);
            events.CloseStreamsOf(associationId);
            logger.LogInformation("association {Former} left for {Adopted}: this box holds no journal and takes the id of the internet hub it pairs with", associationId, theirs);
            associationId = theirs;
            adopted = true;
        }

        // The box enrols under its own hubId (P5-02): the row the internet hub makes is the row
        // the box's entries carry — one key, one row on every hub of the association.
        var enrol = new JsonObject
        {
            ["code"] = code,
            ["deviceName"] = options.Name,
            ["deviceId"] = hub.HubId,
            ["publicKey"] = Fields.Clone(hub.PublicKey),
        };
        HttpResponseMessage enrolResponse;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url + "/auth/enroll"));
            request.Headers.Add(ContractRouteExtensions.CsrfHeader, "1");
            request.Content = new StringContent(Fields.Serialize(enrol), Encoding.UTF8, "application/json");
            enrolResponse = await client.SendAsync(request, context.RequestAborted);
        }
        catch (Exception reached) when (reached is HttpRequestException or TaskCanceledException)
        {
            return new ErrorResult(502, ErrorCodes.PeerUnreachable, "The peer did not answer the enrolment.");
        }
        using (enrolResponse)
        {
            var text = await enrolResponse.Content.ReadAsStringAsync(context.RequestAborted);
            if (enrolResponse.StatusCode != HttpStatusCode.Created)
            {
                string peerCode;
                try
                {
                    peerCode = Fields.String(Fields.ParseObject(text), "code") ?? ErrorCodes.PeerUnreachable;
                }
                catch (JsonException)
                {
                    peerCode = ErrorCodes.PeerUnreachable;
                }
                return enrolResponse.StatusCode switch
                {
                    // The peer minted the code for another box name (P4-18): the admin must mint
                    // one for the name the wizard gave this box, or the box was misnamed.
                    HttpStatusCode.Forbidden when peerCode == ErrorCodes.NameMismatch => Errors.Forbidden(ErrorCodes.NameMismatch, "The peer minted the pairing code for another box name than this box's."),
                    HttpStatusCode.Forbidden => Errors.Forbidden(ErrorCodes.BadCode, "The peer refused the code."),
                    HttpStatusCode.Gone => Errors.Gone(peerCode is ErrorCodes.CodeUsed or ErrorCodes.CodeExpired ? peerCode : ErrorCodes.CodeExpired, "The peer says the code is gone."),
                    _ => new ErrorResult(502, ErrorCodes.PeerUnreachable, "The peer answered the enrolment with " + ((int)enrolResponse.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture) + "."),
                };
            }
            var enrolled = Fields.ParseObject(text);
            var loginDeviceId = Fields.RequireString(enrolled, "deviceId");
            var peer = Peering.NewPeer(url, peerHubId, Fields.RequireString(identity, "name"), Fields.RequireString(identity, "hubRole"), (JsonObject)identity["publicKey"]!, clock.GetUtcNow());
            store.UpsertPeer(associationId, peer);
            store.PutMeta(Peering.LoginDeviceKey(Fields.RequireString(peer, "id")), loginDeviceId);
            peers.Invalidate();
            audit.Write(context, associationId, AuditEvents.PeerPaired, session.IsSetup ? null : session.DeviceId, detail: peerHubId);

            // The same passwords log in on both hubs from now on: log in there as the device just
            // enrolled and exchange the association data (P4-11; both ways and with
            // requireSignatures since P5-02). A failure does not undo the pairing — the row says
            // what happened, and the round exchanges it again.
            var associationBody = Sync.AssociationSync.Body(store.Association(associationId));
            if (associationBody is not null)
            {
                var (cookie, loginError) = await PeerClient.Login(client, url, loginDeviceId, hub, clock, context.RequestAborted);
                var pushError = loginError;
                if (pushError is null)
                {
                    var answer = await PeerClient.PostJson(client, url + "/sync/association", associationBody, cookie!, context.RequestAborted);
                    pushError = PeerClient.TakeAssociation(answer, store, contract, associationId, peerHubId, clock, logger);
                }
                var at = clock.GetUtcNow();
                peer["lastAttempt"] = PeerClient.Outcome(at, 0, pushError is null ? 1 : 0, pushError);
                if (pushError is null)
                {
                    peer["lastSuccessAt"] = Timestamps.Wire(at);
                }
                else
                {
                    audit.Write(context, associationId, AuditEvents.PeerSyncFailed, session.IsSetup ? null : session.DeviceId, detail: "association " + pushError);
                }
                peer["updatedAt"] = Timestamps.Wire(at);
                store.UpsertPeer(associationId, peer);
            }
            events.Publish(associationId, EventNames.Peer, peer);
            // The answer alone says whether this pairing changed the box's association id; the
            // stored row and the event do not carry it.
            var answered = Fields.Clone(peer);
            answered["associationAdopted"] = adopted;
            return Wire.Ok(answered, 201);
        }
    }

    // The row goes, and with it everything the hub kept about the peer in meta (P5-04): the
    // login device, the pull and push watermarks, the refused-up-to marks — a peer paired again
    // under a new id starts from nothing, and nothing of a removed one is left behind. The
    // scheduler forgets its session; a round under way finds the row gone and sweeps again.
    private static IResult Remove(HttpContext context, string peerId, SqliteStore store, PeerDirectory peers, PeerSyncService scheduler, Audit audit)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        if (!Ulids.IsValid(peerId) || store.Peer(session!.AssociationId, peerId) is null)
        {
            return Errors.NotFound();
        }
        store.DeletePeer(session.AssociationId, peerId);
        store.DeleteMetaUnder(PeerRound.MetaPrefix(peerId));
        scheduler.Forget(peerId);
        peers.Invalidate();
        audit.Write(context, session.AssociationId, AuditEvents.PeerRemoved, session.DeviceId, detail: peerId);
        return Results.NoContent();
    }

    // The round starts at the scheduler's next tick and the answer is the row as it now reads
    // (syncing: true); the outcome arrives as a `peer` event and on GET /peers. 409 sync_running
    // while a round with this peer is under way, 409 uplink_down on a box whose uplink is down,
    // and 409 not_initiator on the internet hub, which never calls a box (in the contract since
    // P5-02).
    private static IResult SyncNow(HttpContext context, string peerId, SqliteStore store, PeerSyncService scheduler)
    {
        var (session, error) = Guard.Admin(context);
        if (error is not null)
        {
            return error;
        }
        if (!Ulids.IsValid(peerId) || store.Peer(session!.AssociationId, peerId) is null)
        {
            return Errors.NotFound();
        }
        var refused = scheduler.RequestNow(peerId);
        if (refused is not null)
        {
            return Errors.Conflict(refused, refused switch
            {
                ErrorCodes.SyncRunning => "A round with this peer is under way.",
                ErrorCodes.UplinkDown => "The box's uplink is down; the round runs when it is back.",
                _ => "The internet hub initiates no round; the box's round syncs both ways.",
            });
        }
        return Wire.Ok(store.Peer(session.AssociationId, peerId)!, 202);
    }
}
