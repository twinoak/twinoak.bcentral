using System.Text.Json.Nodes;

namespace BCentral.Hub.Core.Store;

// What the store says about one write.

public enum EntryOutcome
{
    // Stored now.
    Accepted,
    // The same id was already held — same id, same fact — or, for a mesh message_in, the same
    // dedupeKey under another id (the companion's retry and a sync replay look the same).
    Known,
    // (deviceId, deviceSeq) is already held under a different id: a device that forked. The
    // first version stays, this one is refused (sync-protocol.md, the ownership rule).
    DeviceSeqConflict,
    // incidentId is not an incident of the tenant.
    UnknownIncident,
}

public enum UpsertOutcome
{
    // Stored: new, or newer than the held version (newest updatedAt; on a tie the version whose
    // RFC 8785 canonical form sorts higher).
    Accepted,
    // Not newer than the held version; nothing changed.
    Known,
    // The version flips the incident's drill flag, which is fixed at creation; refused as
    // invalid_schema by the merge.
    DrillChanged,
}

// A client's write of an incident or a register entry under the hub's stamp (P5-02): the
// outcome, and the version the hub holds afterwards — the stamped copy when Accepted, the held
// one when Known, null when refused.
public sealed record StampedUpsert(UpsertOutcome Outcome, JsonObject? Stored);

public sealed record DeviceWatermark(string DeviceId, long MaxSeq);

// GET /sync/summary minus the event sequence, which belongs to the HTTP layer (P4-03).
public sealed record SyncSummary(
    IReadOnlyList<DeviceWatermark> Devices,
    string? IncidentsUpdatedAt,
    string? RegisterUpdatedAt,
    string? DevicesUpdatedAt);

// GET /sync/since: one device's entries after a sequence number. NextSeq is the last deviceSeq
// of this page when more follow, null at the end.
public sealed record EntriesPage(string DeviceId, IReadOnlyList<JsonObject> Entries, long? NextSeq);

// GET /sync/incidents and /sync/register: a page by updatedAt then id; Next is the opaque cursor
// of the next page, null at the end.
public sealed record MutablePage(IReadOnlyList<JsonObject> Items, string? Next);

// The hub's own identity as a device: the deviceId minted on first start and kept in meta.
public sealed record HubIdentity(string DeviceId);
