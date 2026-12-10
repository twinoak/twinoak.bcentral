using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Box;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using Microsoft.Data.Sqlite;

namespace BCentral.Hub.Peers;

// The peer sync scheduler (P4-12; sync-protocol.md, "One round between hubs"). On a box: every
// tick it reads the agent's status.json for the uplink; while the uplink is up it runs a round
// (PeerRound) with every internet peer whose last round is 60 s old, at once when the uplink
// comes up, at once on POST /peers/{id}/sync-now, and never while the uplink is down — no call
// leaves the box then. One round at a time, plain and linear. The outcome of every round goes on
// the peer row (lastAttempt, lastSuccessAt, syncing) for GET /peers and out as the `peer` event;
// a failure is also an audit row. On the internet hub the service does nothing: the internet hub
// never calls anyone, it syncs back to a box when that box calls.
public sealed class PeerSyncService : BackgroundService
{
    private readonly SqliteStore store;
    private readonly HubOptions options;
    private readonly BoxFiles files;
    private readonly EventBus events;
    private readonly HomeAssociation home;
    private readonly HubIdentityInfo hub;
    private readonly OpenApiContract contract;
    private readonly RadioService radio;
    private readonly IHttpClientFactory clients;
    private readonly TimeProvider clock;
    private readonly ILogger<PeerSyncService> logger;
    private readonly object gate = new();
    private readonly SemaphoreSlim wake = new(0);
    private readonly HashSet<string> running = new(StringComparer.Ordinal);
    private readonly HashSet<string> requested = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> dueAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PeerSession> sessions = new(StringComparer.Ordinal);
    private bool wasUp;

    public PeerSyncService(SqliteStore store, HubOptions options, BoxFiles files, EventBus events, HomeAssociation home, HubIdentityInfo hub, OpenApiContract contract, RadioService radio, IHttpClientFactory clients, TimeProvider clock, ILogger<PeerSyncService> logger)
    {
        this.store = store;
        this.options = options;
        this.files = files;
        this.events = events;
        this.home = home;
        this.hub = hub;
        this.contract = contract;
        this.radio = radio;
        this.clients = clients;
        this.clock = clock;
        this.logger = logger;
    }

    // The agent's word (status.json, `uplink.up`); no file or no uplink block reads as down.
    public bool UplinkUp()
    {
        var status = files.ReadJson(files.Status);
        return status?["uplink"] is JsonObject uplink && (Fields.Boolean(uplink, "up") ?? false);
    }

    public bool IsRunning(string peerId)
    {
        lock (gate)
        {
            return running.Contains(peerId);
        }
    }

    // Both facts at one moment (P5-24): whether a round with the peer is running — what
    // sync-now's 409 is decided by — and what the peer row says. Never (true, false).
    public (bool Running, bool Syncing) State(string peerId)
    {
        lock (gate)
        {
            return (running.Contains(peerId), store.Peer(home.AssociationId, peerId) is { } peer && (Fields.Boolean(peer, "syncing") ?? false));
        }
    }

    // DELETE /peers/{id}: the session with the peer, its schedule and a pending request go.
    public void Forget(string peerId)
    {
        lock (gate)
        {
            sessions.Remove(peerId);
            dueAt.Remove(peerId);
            requested.Remove(peerId);
        }
    }

    // POST /peers/{id}/sync-now: the round starts at the next tick. Null when it will; else the
    // 409 code — sync_running, uplink_down, or not_initiator on the internet hub.
    public string? RequestNow(string peerId)
    {
        if (!options.IsBox)
        {
            return ErrorCodes.NotInitiator;
        }
        if (!UplinkUp())
        {
            return ErrorCodes.UplinkDown;
        }
        lock (gate)
        {
            if (running.Contains(peerId))
            {
                return ErrorCodes.SyncRunning;
            }
            requested.Add(peerId);
            // The row says so before the caller reads it back; the loop cannot start the round
            // before this lock is released.
            SetSyncing(peerId, true);
        }
        wake.Release();
        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsBox)
        {
            logger.LogInformation("peer sync: an internet hub initiates no round; the boxes call it");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Tick(stoppingToken);
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or ArgumentException or SqliteException or StoreBusyException)
            {
                // A store that stayed busy (P5-26) ends this round where it stood: what it had
                // written is written, its watermarks say how far it came, the row's `syncing` is
                // cleared by RunRound, and the next tick starts a round again.
                logger.LogWarning("peer sync: {Error}", error.Message);
            }
            try
            {
                await wake.WaitAsync(Limits.PeerSyncTick, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task Tick(CancellationToken token)
    {
        var up = UplinkUp();
        if (up && !wasUp)
        {
            logger.LogInformation("peer sync: the uplink is up; a round with every peer now");
            lock (gate)
            {
                dueAt.Clear();
            }
        }
        else if (!up && wasUp)
        {
            logger.LogInformation("peer sync: the uplink is down; no round until it is back");
        }
        wasUp = up;
        if (!up)
        {
            // A request accepted a moment before the uplink went: nothing runs, the row says so.
            lock (gate)
            {
                foreach (var peerId in requested)
                {
                    SetSyncing(peerId, false);
                }
                requested.Clear();
            }
            return;
        }
        foreach (var peer in store.Peers(home.AssociationId).OrderBy(p => Fields.RequireString(p, "pairedAt"), StringComparer.Ordinal))
        {
            if (Fields.String(peer, "role") != HubOptions.RoleInternet)
            {
                // A box is not reachable from anywhere; two boxes meet through the internet hub.
                continue;
            }
            var peerId = Fields.RequireString(peer, "id");
            bool due;
            lock (gate)
            {
                due = requested.Contains(peerId) || !dueAt.TryGetValue(peerId, out var at) || at <= clock.GetUtcNow();
            }
            if (!due || token.IsCancellationRequested)
            {
                continue;
            }
            await RunRound(peer, token);
            lock (gate)
            {
                dueAt[peerId] = clock.GetUtcNow() + Limits.PeerSyncInterval;
            }
        }
    }

    private async Task RunRound(JsonObject peer, CancellationToken token)
    {
        var peerId = Fields.RequireString(peer, "id");
        var name = Fields.RequireString(peer, "name");
        // The row's `syncing` is set and cleared under the lock that decides 409 sync_running
        // (P5-24): whoever reads the row as not syncing is not then refused as running, at the
        // start of a round as little as at its end.
        lock (gate)
        {
            running.Add(peerId);
            requested.Remove(peerId);
            SetSyncing(peerId, true);
        }
        var recorded = false;
        try
        {
            var loginDeviceId = store.GetMeta(Peering.LoginDeviceKey(peerId));
            PeerRound.Result result;
            string? announceError = null;
            if (loginDeviceId is not null && Takeover.Pending(store, peerId))
            {
                // A spare box that took over (P5-12): the peer learns of the successor before
                // the first round, from the box it succeeds — that key's last use.
                using var announcer = clients.CreateClient(PeerRoutes.HttpClientName);
                announcer.Timeout = Limits.PeerRequestTimeout;
                announceError = await Succession.Announce(store, home.AssociationId, peer, hub, announcer, clock, logger, token);
                lock (gate)
                {
                    sessions.Remove(peerId);
                }
            }
            if (announceError is not null)
            {
                result = new PeerRound.Result(0, 0, announceError);
            }
            else if (loginDeviceId is null)
            {
                logger.LogWarning("peer {Peer}: no login device is kept for it; pair again", name);
                result = new PeerRound.Result(0, 0, ErrorCodes.PeerUnreachable);
            }
            else
            {
                PeerSession session;
                lock (gate)
                {
                    if (!sessions.TryGetValue(peerId, out session!))
                    {
                        session = new PeerSession(Fields.RequireString(peer, "url"), loginDeviceId);
                        sessions[peerId] = session;
                    }
                }
                using var client = clients.CreateClient(PeerRoutes.HttpClientName);
                client.Timeout = Limits.PeerRequestTimeout;
                result = await new PeerRound(store, contract, events, radio, hub, clock, logger, home.AssociationId, peer, session, client, token).Run();
            }
            lock (gate)
            {
                // The outcome on the row (syncing: false) and the round over, as one step.
                running.Remove(peerId);
                Record(peerId, name, result);
                recorded = true;
            }
        }
        finally
        {
            if (!recorded)
            {
                // A round that ended without an outcome (the hub is stopping, the store threw):
                // over all the same, and the row says so.
                lock (gate)
                {
                    running.Remove(peerId);
                    SetSyncing(peerId, false);
                }
            }
        }
    }

    // The outcome onto the peer row and out as the `peer` event; a failure is an audit row too.
    private void Record(string peerId, string name, PeerRound.Result result)
    {
        var at = clock.GetUtcNow();
        var peer = store.Peer(home.AssociationId, peerId);
        if (peer is null)
        {
            // Removed during the round: nothing to write it on, and nothing to resurrect — the
            // watermarks the round wrote after the removal's sweep go too (P5-04).
            Forget(peerId);
            store.DeleteMetaUnder(PeerRound.MetaPrefix(peerId));
            logger.LogInformation("peer {Peer}: removed during the round", name);
            return;
        }
        peer["lastAttempt"] = PeerClient.Outcome(at, result.Pulled, result.Pushed, result.Error);
        if (result.Error is null)
        {
            peer["lastSuccessAt"] = Timestamps.Wire(at);
            logger.LogInformation("peer {Peer}: round ok, {Pulled} pulled, {Pushed} pushed", name, result.Pulled, result.Pushed);
        }
        else
        {
            store.AppendAudit(home.AssociationId, AuditEvents.PeerSyncFailed, at, hub.HubId, detail: "round " + result.Error);
            logger.LogWarning("peer {Peer}: round failed with {Error} after {Pulled} pulled, {Pushed} pushed", name, result.Error, result.Pulled, result.Pushed);
        }
        peer["syncing"] = false;
        peer["updatedAt"] = Timestamps.Wire(at);
        store.UpsertPeer(home.AssociationId, peer);
        events.Publish(home.AssociationId, EventNames.Peer, peer);
    }

    private void SetSyncing(string peerId, bool syncing)
    {
        var peer = store.Peer(home.AssociationId, peerId);
        if (peer is null || (Fields.Boolean(peer, "syncing") ?? false) == syncing)
        {
            return;
        }
        peer["syncing"] = syncing;
        peer["updatedAt"] = Timestamps.Wire(clock.GetUtcNow());
        store.UpsertPeer(home.AssociationId, peer);
        events.Publish(home.AssociationId, EventNames.Peer, peer);
    }
}
