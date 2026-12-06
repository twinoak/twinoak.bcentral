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
}

public static class RejectKinds
{
    public const string Entry = "entry";
    public const string Incident = "incident";
    public const string Register = "register";
    public const string Device = "device";
}

// One refused object: its id, which shape, why, and for invalid_schema the JSON pointer.
public sealed record RejectedObject(string Id, string Kind, string Reason, string? Pointer = null);

// What POST /sync/entries answers, plus the objects that were stored (the HTTP layer fans each
// one out as an event).
public sealed record PushResult(
    int Accepted,
    int Known,
    IReadOnlyList<RejectedObject> Rejected,
    IReadOnlyList<JsonObject> AcceptedIncidents,
    IReadOnlyList<JsonObject> AcceptedRegister,
    IReadOnlyList<JsonObject> AcceptedEntries);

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
    // bad_signature, signature_required) or null to let it through. Null: no rule, every
    // valid entry is taken — what a trusted import (the CLI, the tests) does.
    public static PushResult Import(SqliteStore store, string associationId, JsonObject envelope, Func<JsonObject, string?>? ownership = null)
    {
        CheckFrame(store.Validator, envelope);
        return store.Transact(writer => Import(writer, associationId, envelope, ownership));
    }

    public static PushResult Import(SqliteStore.Writer writer, string associationId, JsonObject envelope, Func<JsonObject, string?>? ownership = null)
    {
        var accepted = 0;
        var known = 0;
        var rejected = new List<RejectedObject>();
        var acceptedIncidents = new List<JsonObject>();
        var acceptedRegister = new List<JsonObject>();
        var acceptedEntries = new List<JsonObject>();

        foreach (var incident in Objects(envelope, "incidents", RejectKinds.Incident, rejected))
        {
            try
            {
                switch (writer.UpsertIncident(associationId, incident))
                {
                    case UpsertOutcome.Accepted:
                        accepted++;
                        acceptedIncidents.Add(incident);
                        break;
                    case UpsertOutcome.Known:
                        known++;
                        break;
                    case UpsertOutcome.DrillChanged:
                        rejected.Add(new RejectedObject(Fields.RequireString(incident, "id"), RejectKinds.Incident, RejectReasons.InvalidSchema, "/drill"));
                        break;
                }
            }
            catch (ValidationError error)
            {
                rejected.Add(Invalid(incident, RejectKinds.Incident, error));
            }
        }

        foreach (var entry in Objects(envelope, "register", RejectKinds.Register, rejected))
        {
            try
            {
                switch (writer.UpsertRegisterEntry(associationId, entry))
                {
                    case UpsertOutcome.Accepted:
                        accepted++;
                        acceptedRegister.Add(entry);
                        break;
                    case UpsertOutcome.Known:
                        known++;
                        break;
                    default:
                        throw new InvalidOperationException("a register entry has no drill flag");
                }
            }
            catch (ValidationError error)
            {
                rejected.Add(Invalid(entry, RejectKinds.Register, error));
            }
        }

        foreach (var entry in Objects(envelope, "entries", RejectKinds.Entry, rejected))
        {
            try
            {
                if (ownership is not null)
                {
                    // The rule reads a validated entry; validate first so it is never handed
                    // something of another shape.
                    writer.Validate(SchemaShape.JournalEntry, entry);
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
                rejected.Add(Invalid(entry, RejectKinds.Entry, error));
            }
        }

        return new PushResult(accepted, known, rejected, acceptedIncidents, acceptedRegister, acceptedEntries);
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

    // The objects of one array. An element that is not an object cannot be judged by id: it is
    // rejected under the id "" with the array index as pointer.
    private static IEnumerable<JsonObject> Objects(JsonObject envelope, string name, string kind, List<RejectedObject> rejected)
    {
        if (envelope[name] is not JsonArray array)
        {
            yield break;
        }
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject obj)
            {
                yield return obj;
            }
            else
            {
                rejected.Add(new RejectedObject("", kind, RejectReasons.InvalidSchema, $"/{name}/{i}"));
            }
        }
    }

    private static RejectedObject Invalid(JsonObject obj, string kind, ValidationError error)
    {
        var id = Fields.String(obj, "id");
        return new RejectedObject(id is not null && Ulids.IsValid(id) ? id : "", kind, RejectReasons.InvalidSchema, error.Pointer);
    }
}
