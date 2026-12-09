using System.Text.Json.Nodes;

namespace BCentral.Hub.Core.Store;

// What the store says about the auth-side rows (P4-03). The Device, Peer and AuditRow objects
// themselves travel as JsonObject in the contract's shapes (sync-api.openapi.yaml), as the
// journal's do; the records here add the columns that are the hub's own.

// One enrolled device: its tenant, the Device object as synced, and this hub's last-seen time.
public sealed record DeviceRow(string AssociationId, JsonObject Device, string? LastSeenAt);

// One session with the device it belongs to; role and revoked are read off the device on every
// request, so a revocation is seen on the next call.
public sealed record SessionRow(string DeviceId, DateTimeOffset ExpiresAt, JsonObject Session, JsonObject Device);

// The association's hashes and when either was last set (the wire spelling; a peer's push wins by it).
// What a store holds of the journal (P5-15): a box that holds none of the three may take its
// internet hub's association id at pairing.
public sealed record JournalCounts(long Entries, long Incidents, long Register)
{
    public bool Empty => Entries == 0 && Incidents == 0 && Register == 0;
}

// SqliteStore.AdoptAssociation: whether the store was re-keyed, and the counts that decided.
public sealed record AdoptionOutcome(bool Adopted, JournalCounts Counts);

public sealed record AssociationRow(string? StaffPasswordHash, string? AdminPasswordHash, bool RequireSignatures, string UpdatedAt);

// One open enrolment code (invitation or pairing), read hub-wide for the constant-time compare.
// ForDeviceId: the device a staff invitation was minted for (P5-10) — the only code that
// re-enrols a device under its id; null for a newcomer's code and for every pairing code.
public sealed record InvitationRow(
    string AssociationId,
    string Id,
    string Code,
    string Role,
    string? Name,
    string? VoucherDeviceId,
    DateTimeOffset ExpiresAt,
    long WrongGuesses,
    bool Used,
    bool Dead,
    string? ForDeviceId = null);

// One open code as the caps count it (P5-02): who minted it and when it stops counting.
public sealed record OpenInvitation(string? VoucherDeviceId, DateTimeOffset ExpiresAt);

// One ring row of GET /events: the hub-wide sequence, the event name and the JSON data as text.
public sealed record EventRow(long Seq, string Event, string At, string Data);

// The hub's own key pair (ECDSA P-256), minted on first start and kept in meta as PKCS#8.
public sealed record HubKey(byte[] Pkcs8PrivateKey);
