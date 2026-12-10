using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;

namespace BCentral.Hub.Core.Merge;

// The reasons of PushResult.rejected (sync-api.openapi.yaml, RejectedObject.reason).
public static class RejectReasons
{
    public const string InvalidSchema = "invalid_schema";
    public const string NotYourDevice = "not_your_device";
    public const string UnknownDevice = "unknown_device";
    public const string HubOnly = "hub_only";
    public const string UnknownIncident = "unknown_incident";
    public const string DeviceSeqConflict = "device_seq_conflict";
    public const string DeviceRevoked = "device_revoked";
    public const string BadSignature = "bad_signature";
    public const string SignatureRequired = "signature_required";
    // P5-10: signed with a key a re-enrolment replaced, pushed after that key's validUntil.
    public const string KeyRotated = "key_rotated";
}

public static class RejectKinds
{
    public const string Entry = "entry";
    public const string Incident = "incident";
    public const string Register = "register";
    public const string Device = "device";
}

// One refused object: its id, which shape, why, and for invalid_schema the JSON pointer. When
// the id could not be read (Id is ""), List and Index say where the object stood in the pushed
// body (P5-28), so the pusher can tell which of its own objects it was.
public sealed record RejectedObject(string Id, string Kind, string Reason, string? Pointer = null, string? List = null, int? Index = null);

// What POST /sync/entries answers, plus the objects that were stored (the HTTP layer fans each
// one out as an event).
public sealed record PushResult(
    int Accepted,
    int Known,
    IReadOnlyList<RejectedObject> Rejected,
    IReadOnlyList<JsonObject> AcceptedIncidents,
    IReadOnlyList<JsonObject> AcceptedRegister,
    IReadOnlyList<JsonObject> AcceptedEntries)
{
    // The incidents and register entries stored under the hub's own stamp (a client's push,
    // P5-02): what the client sent as updatedAt and what the hub wrote instead.
    public IReadOnlyList<StampedObject> Stamped { get; init; } = [];

    // Every incident and register entry of a client's push that the hub holds afterwards —
    // accepted or known — with the stamp it holds it under (P5-16: the answer's `stamped`, so
    // the client's copy takes the hub's stamp). Empty for a hub's push: its stamps are kept.
    public IReadOnlyList<HeldObject> Held { get; init; } = [];
}

public sealed record HeldObject(string Kind, string Id, string UpdatedAt);

public sealed record StampedObject(string Kind, string Id, string ClientUpdatedAt, string HubUpdatedAt);

// The envelope itself did not have the contract's shape (format, version, deviceId, exportedAt
// and the three arrays): the whole body is refused — 400 invalid_body on the wire.
public sealed class InvalidEnvelopeError : Exception
{
    public InvalidEnvelopeError(ValidationFailure failure)
        : base(failure.ToString())
    {
        Failure = failure;
    }

    public ValidationFailure Failure { get; }
}

// Union merge of an envelope into a tenant's store (sync-protocol.md: "the union of two sets of
// entries is the merge; there is nothing to resolve"). Incidents first, then the register,
// then the entries, all in one transaction; each object is accepted, known or rejected on its
// own — a batch is never rejected for one bad object. Importing the same envelope twice
// accepts everything once and knows everything the second time; importing A then B holds the
// same rows as B then A.
public static class Union
{
    // `ownership` is the HTTP layer's rule (P4-03): given an entry that passed the schema,
    // return a reject reason (not_your_device, unknown_device, hub_only, device_revoked,
    // bad_signature, signature_required, key_rotated) or null to let it through. Null: no rule, every
    // valid entry is taken — what a trusted import (the CLI, the tests) does.
    //
    // `stamp` is the hub's clock when the envelope is a client's (a staff or admin session,
    // P5-02): the updatedAt of its incidents and register entries is not asked, a version whose
    // content is new is stored under the hub's stamp, and the accepted lists carry the stamped
    // copies. Null — a hub's push, a trusted import — keeps every stamp and lets the newest win.
    public static PushResult Import(SqliteStore store, string associationId, JsonObject envelope, Func<JsonObject, string?>? ownership = null, DateTimeOffset? stamp = null)
    {
        CheckFrame(store.Validator, envelope);
        return store.Transact(writer => Import(writer, associationId, envelope, ownership, stamp));
    }

    public static PushResult Import(SqliteStore.Writer writer, string associationId, JsonObject envelope, Func<JsonObject, string?>? ownership = null, DateTimeOffset? stamp = null)
    {
        var accepted = 0;
        var known = 0;
        var rejected = new List<RejectedObject>();
        var acceptedIncidents = new List<JsonObject>();
        var acceptedRegister = new List<JsonObject>();
        var acceptedEntries = new List<JsonObject>();
        var stamped = new List<StampedObject>();
        var held = new List<HeldObject>();

        foreach (var (incident, at) in Objects(envelope, "incidents", RejectKinds.Incident, rejected))
        {
            try
            {
                var upsert = stamp is null
                    ? new StampedUpsert(writer.UpsertIncident(associationId, incident), incident)
                    : writer.IngestIncident(associationId, incident, stamp.Value);
                switch (upsert.Outcome)
                {
                    case UpsertOutcome.Accepted:
                        accepted++;
                        acceptedIncidents.Add(upsert.Stored!);
                        if (stamp is not null)
                        {
                            stamped.Add(Stamped(RejectKinds.Incident, incident, upsert.Stored!));
                            held.Add(Held(RejectKinds.Incident, upsert.Stored!));
                        }
                        break;
                    case UpsertOutcome.Known:
                        known++;
                        if (stamp is not null)
                        {
                            held.Add(Held(RejectKinds.Incident, upsert.Stored!));
                        }
                        break;
                    case UpsertOutcome.DrillChanged:
                        rejected.Add(new RejectedObject(Fields.RequireString(incident, "id"), RejectKinds.Incident, RejectReasons.InvalidSchema, "/drill"));
                        break;
                }
            }
            catch (ValidationError error)
            {
                rejected.Add(Invalid(incident, RejectKinds.Incident, "incidents", at, error));
            }
        }

        foreach (var (entry, at) in Objects(envelope, "register", RejectKinds.Register, rejected))
        {
            try
            {
                var upsert = stamp is null
                    ? new StampedUpsert(writer.UpsertRegisterEntry(associationId, entry), entry)
                    : writer.IngestRegisterEntry(associationId, entry, stamp.Value);
                switch (upsert.Outcome)
                {
                    case UpsertOutcome.Accepted:
                        accepted++;
                        acceptedRegister.Add(upsert.Stored!);
                        if (stamp is not null)
                        {
                            stamped.Add(Stamped(RejectKinds.Register, entry, upsert.Stored!));
                            held.Add(Held(RejectKinds.Register, upsert.Stored!));
                        }
                        break;
                    case UpsertOutcome.Known:
                        known++;
                        if (stamp is not null)
                        {
                            held.Add(Held(RejectKinds.Register, upsert.Stored!));
                        }
                        break;
                    default:
                        throw new InvalidOperationException("a register entry has no drill flag");
                }
            }
            catch (ValidationError error)
            {
                rejected.Add(Invalid(entry, RejectKinds.Register, "register", at, error));
            }
        }

        foreach (var (entry, at) in Objects(envelope, "entries", RejectKinds.Entry, rejected))
        {
            try
            {
                if (ownership is not null)
                {
                    // The rule reads a validated entry; validate first so it is never handed
                    // something of another shape.
                    writer.Validate(SchemaShape.JournalEntry, entry);
                    // `known` before the signature (P5-17; P5-10's note): an entry the store
                    // already holds, id and content alike, is known whatever has happened to
                    // its key since — a client that pushes its journal again after its old
                    // key's validUntil is not told key_rotated about entries the hub has. Only
                    // an entry that is new is judged.
                    if (writer.HoldsSame(associationId, entry))
                    {
                        known++;
                        continue;
                    }
                    var reason = ownership(entry);
                    if (reason is not null)
                    {
                        rejected.Add(new RejectedObject(Fields.RequireString(entry, "id"), RejectKinds.Entry, reason));
                        continue;
                    }
                }
                switch (writer.AppendEntry(associationId, entry))
                {
                    case EntryOutcome.Accepted:
                        accepted++;
                        acceptedEntries.Add(entry);
                        break;
                    case EntryOutcome.Known:
                        known++;
                        break;
                    case EntryOutcome.DeviceSeqConflict:
                        rejected.Add(new RejectedObject(Fields.RequireString(entry, "id"), RejectKinds.Entry, RejectReasons.DeviceSeqConflict));
                        break;
                    case EntryOutcome.UnknownIncident:
                        rejected.Add(new RejectedObject(Fields.RequireString(entry, "id"), RejectKinds.Entry, RejectReasons.UnknownIncident));
                        break;
                }
            }
            catch (ValidationError error)
            {
                rejected.Add(Invalid(entry, RejectKinds.Entry, "entries", at, error));
            }
        }

        return new PushResult(accepted, known, rejected, acceptedIncidents, acceptedRegister, acceptedEntries) { Stamped = stamped, Held = held };
    }

    private static HeldObject Held(string kind, JsonObject stored)
    {
        return new HeldObject(kind, Fields.RequireString(stored, "id"), Fields.RequireString(stored, "updatedAt"));
    }

    private static StampedObject Stamped(string kind, JsonObject sent, JsonObject stored)
    {
        return new StampedObject(kind, Fields.RequireString(stored, "id"), Fields.RequireString(sent, "updatedAt"), Fields.RequireString(stored, "updatedAt"));
    }

    // The envelope's frame must have the contract's shape; the objects inside are judged one by
    // one. Validating a copy with the arrays emptied checks exactly the frame. An export's
    // `devices` (P4-16: the keys a verifier needs) are read by the verifier only; a push never
    // takes device rows from an envelope (devices travel by POST /sync/devices, hubs only).
    public static void CheckFrame(SchemaValidator validator, JsonObject envelope)
    {
        var frame = Fields.Clone(envelope);
        foreach (var name in new[] { "incidents", "register", "entries", "devices" })
        {
            if (frame[name] is JsonArray)
            {
                frame[name] = new JsonArray();
            }
        }
        var failure = validator.Check(SchemaShape.Envelope, frame);
        if (failure is not null)
        {
            throw new InvalidEnvelopeError(failure);
        }
    }

    // The objects of one array, each with its place in it. An element that is not an object
    // cannot be judged by id: it is rejected under the id "" with the array index as pointer,
    // and the list and the place named (P5-28).
    private static IEnumerable<(JsonObject Obj, int Index)> Objects(JsonObject envelope, string name, string kind, List<RejectedObject> rejected)
    {
        if (envelope[name] is not JsonArray array)
        {
            yield break;
        }
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject obj)
            {
                yield return (obj, i);
            }
            else
            {
                rejected.Add(new RejectedObject("", kind, RejectReasons.InvalidSchema, $"/{name}/{i}", name, i));
            }
        }
    }

    // An object the schema refused: under its id when that is a ULID, else under "" with the
    // list and the place it stood at (P5-28) — a malformed id is never echoed (P4-17).
    private static RejectedObject Invalid(JsonObject obj, string kind, string list, int index, ValidationError error)
    {
        var id = Fields.String(obj, "id");
        return id is not null && Ulids.IsValid(id)
            ? new RejectedObject(id, kind, RejectReasons.InvalidSchema, error.Pointer)
            : new RejectedObject("", kind, RejectReasons.InvalidSchema, error.Pointer, list, index);
    }
}
