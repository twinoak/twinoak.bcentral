using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using Xunit;

namespace BCentral.Hub.Tests;

// The merge rules of sync-protocol.md, one by one.
public sealed class UnionTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    private static JsonObject Entry(string id, long seq, string type, Action<JsonObject>? more = null)
    {
        var entry = new JsonObject
        {
            ["id"] = id,
            ["incidentId"] = Fixtures.Incident,
            ["deviceId"] = Fixtures.Device,
            ["deviceSeq"] = seq,
            ["timestamp"] = "2026-10-28T20:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = type,
        };
        if (type == EntryTypes.Note)
        {
            entry["text"] = "a note";
        }
        more?.Invoke(entry);
        return entry;
    }

    private PushResult Import(params JsonObject[] entries)
    {
        var walkthrough = Fixtures.Walkthrough();
        var envelope = Fixtures.Envelope(Fixtures.Device, [(JsonObject)walkthrough["incidents"]![0]!], [], entries);
        return Union.Import(temp.Store, Fixtures.Tenant, envelope);
    }

    [Fact]
    public void A_rejected_entry_leaves_the_store_unchanged_and_the_rest_is_stored()
    {
        var good = Entry(Fixtures.Id(1), 101, EntryTypes.Note);
        var broken = Entry(Fixtures.Id(2), 102, EntryTypes.MessageOut, e =>
        {
            e["transport"] = Transports.Mesh;
            e["counterpartyId"] = Fixtures.Hans;
            // no text
        });
        var result = Import(good, broken);

        Assert.Equal(2, result.Accepted); // the incident and the note
        var rejected = Assert.Single(result.Rejected);
        Assert.Equal(Fixtures.Id(2), rejected.Id);
        Assert.Equal(RejectKinds.Entry, rejected.Kind);
        Assert.Equal(RejectReasons.InvalidSchema, rejected.Reason);
        Assert.Equal("/text", rejected.Pointer);
        Assert.NotNull(temp.Store.Entry(Fixtures.Tenant, Fixtures.Id(1)));
        Assert.Null(temp.Store.Entry(Fixtures.Tenant, Fixtures.Id(2)));
        Assert.Single(temp.Store.AllEntries(Fixtures.Tenant));
    }

    [Fact]
    public void An_object_whose_id_is_not_read_is_refused_by_its_list_and_place()
    {
        // P5-28: a malformed id is never echoed, so the rejection says where the object stood.
        var good = Entry(Fixtures.Id(1), 101, EntryTypes.Note);
        var lowercase = Entry(Fixtures.Id(2).ToLowerInvariant(), 102, EntryTypes.Note);
        var withId = Entry(Fixtures.Id(3), 103, EntryTypes.Note, e => e.Remove("text"));
        var walkthrough = Fixtures.Walkthrough();
        var envelope = Fixtures.Envelope(Fixtures.Device, [(JsonObject)walkthrough["incidents"]![0]!], [], [good, lowercase, withId]);
        ((JsonArray)envelope["register"]!).Add(JsonValue.Create("not an object"));
        var result = Union.Import(temp.Store, Fixtures.Tenant, envelope);

        Assert.Equal(2, result.Accepted); // the incident and the good note
        Assert.Equal(3, result.Rejected.Count);
        var notAnObject = result.Rejected.Single(r => r.Kind == RejectKinds.Register);
        Assert.Equal(("", "register", 0, "/register/0"), (notAnObject.Id, notAnObject.List, notAnObject.Index, notAnObject.Pointer));
        var unread = result.Rejected.Single(r => r.Kind == RejectKinds.Entry && r.Id == "");
        Assert.Equal(("entries", 1, RejectReasons.InvalidSchema), (unread.List, unread.Index, unread.Reason));
        // An object refused under its id names no place.
        var read = result.Rejected.Single(r => r.Id == Fixtures.Id(3));
        Assert.Equal("/text", read.Pointer);
        Assert.Null(read.List);
        Assert.Null(read.Index);
    }

    [Fact]
    public void The_same_deviceSeq_under_another_id_is_a_fork_and_is_refused()
    {
        var first = Entry(Fixtures.Id(1), 101, EntryTypes.Note);
        var fork = Entry(Fixtures.Id(2), 101, EntryTypes.Note, e => e["text"] = "another note");
        Assert.Equal(1 + 1, Import(first).Accepted);

        var result = Import(fork);
        Assert.Equal(0, result.Accepted);
        Assert.Equal(1, result.Known); // the incident
        var rejected = Assert.Single(result.Rejected);
        Assert.Equal(Fixtures.Id(2), rejected.Id);
        Assert.Equal(RejectReasons.DeviceSeqConflict, rejected.Reason);
        // The first version stays.
        Assert.Equal("a note", Fields.String(temp.Store.Entry(Fixtures.Tenant, Fixtures.Id(1))!, "text"));
        Assert.Null(temp.Store.Entry(Fixtures.Tenant, Fixtures.Id(2)));
    }

    [Fact]
    public void Same_id_is_same_fact_even_when_the_json_differs()
    {
        var note = Entry(Fixtures.Id(1), 101, EntryTypes.Note);
        Import(note);
        var sameIdOtherText = Entry(Fixtures.Id(1), 101, EntryTypes.Note, e => e["text"] = "edited behind the store's back");
        var result = Import(sameIdOtherText);
        Assert.Equal(0, result.Accepted);
        Assert.Equal(2, result.Known);
        Assert.Equal("a note", Fields.String(temp.Store.Entry(Fixtures.Tenant, Fixtures.Id(1))!, "text"));
    }

    [Fact]
    public void A_mesh_message_in_with_a_known_dedupeKey_under_a_new_id_is_known()
    {
        var walkthrough = Fixtures.Walkthrough();
        Union.Import(temp.Store, Fixtures.Tenant, walkthrough);
        var replay = Fixtures.WalkthroughEntry(Fixtures.W.FreeTextIn);
        replay["id"] = Fixtures.Id(7);
        replay["deviceSeq"] = 200;
        var result = Import(replay);
        Assert.Equal(0, result.Accepted);
        Assert.Equal(2, result.Known);
        Assert.Empty(result.Rejected);
        Assert.Null(temp.Store.Entry(Fixtures.Tenant, Fixtures.Id(7)));

        // The same key on a non-mesh incoming message is not the companion's retry: it is stored.
        var byPhone = Fixtures.WalkthroughEntry(Fixtures.W.FreeTextIn);
        byPhone["id"] = Fixtures.Id(8);
        byPhone["deviceSeq"] = 201;
        byPhone["transport"] = Transports.Phone;
        Assert.Equal(1, Import(byPhone).Accepted);
    }

    [Fact]
    public void An_entry_of_an_unknown_incident_is_rejected()
    {
        var stray = Entry(Fixtures.Id(1), 101, EntryTypes.Note, e => e["incidentId"] = "01JB8ZK3QX9V2M4N6P8R0T2W00");
        var result = Import(stray);
        var rejected = Assert.Single(result.Rejected);
        Assert.Equal(RejectReasons.UnknownIncident, rejected.Reason);
        Assert.Empty(temp.Store.AllEntries(Fixtures.Tenant));
    }

    [Fact]
    public void An_incident_in_the_same_envelope_counts_as_known_to_its_entries()
    {
        var incident = new JsonObject
        {
            ["id"] = Fixtures.Id(50),
            ["name"] = "Øvelse",
            ["createdAt"] = "2026-10-28T20:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = Fixtures.Device,
            ["updatedAt"] = "2026-10-28T20:00:00Z",
            ["createdBy"] = "Thomas",
            ["drill"] = true,
        };
        var note = Entry(Fixtures.Id(1), 101, EntryTypes.Note, e => e["incidentId"] = Fixtures.Id(50));
        var result = Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Envelope(Fixtures.Device, [incident], [], [note]));
        Assert.Equal(2, result.Accepted);
        Assert.Empty(result.Rejected);
    }

    [Fact]
    public void The_ownership_hook_rejects_with_its_reason_and_stores_the_rest()
    {
        var mine = Entry(Fixtures.Id(1), 101, EntryTypes.Note);
        var theirs = Entry(Fixtures.Id(2), 1, EntryTypes.Note, e => e["deviceId"] = "01JB8ZK3QX9V2M4N6P8R0T2W00");
        var walkthrough = Fixtures.Walkthrough();
        var envelope = Fixtures.Envelope(Fixtures.Device, [(JsonObject)walkthrough["incidents"]![0]!], [], [mine, theirs]);
        var result = Union.Import(temp.Store, Fixtures.Tenant, envelope,
            entry => Fields.String(entry, "deviceId") == Fixtures.Device ? null : RejectReasons.NotYourDevice);
        Assert.Equal(2, result.Accepted);
        var rejected = Assert.Single(result.Rejected);
        Assert.Equal(Fixtures.Id(2), rejected.Id);
        Assert.Equal(RejectReasons.NotYourDevice, rejected.Reason);
        Assert.Null(temp.Store.Entry(Fixtures.Tenant, Fixtures.Id(2)));
    }

    [Fact]
    public void An_envelope_without_the_frame_is_refused_whole()
    {
        var envelope = Fixtures.Walkthrough();
        envelope.Remove("exportedAt");
        var error = Assert.Throws<InvalidEnvelopeError>(() => Union.Import(temp.Store, Fixtures.Tenant, envelope));
        Assert.Equal("/exportedAt", error.Failure.Pointer);
        Assert.Empty(temp.Store.AllEntries(Fixtures.Tenant));
        Assert.Empty(temp.Store.AllIncidents(Fixtures.Tenant));

        var wrongFormat = Fixtures.Walkthrough();
        wrongFormat["format"] = "something-else";
        Assert.Throws<InvalidEnvelopeError>(() => Union.Import(temp.Store, Fixtures.Tenant, wrongFormat));
    }

    [Fact]
    public void An_element_that_is_not_an_object_is_rejected_by_position()
    {
        var envelope = Fixtures.Walkthrough();
        envelope["entries"]!.AsArray().Add(JsonValue.Create("not an entry"));
        var result = Union.Import(temp.Store, Fixtures.Tenant, envelope);
        Assert.Equal(15, result.Accepted);
        var rejected = Assert.Single(result.Rejected);
        Assert.Equal("", rejected.Id);
        Assert.Equal("/entries/13", rejected.Pointer);
        Assert.Equal(RejectReasons.InvalidSchema, rejected.Reason);
    }

    [Fact]
    public void Accepted_objects_are_handed_back_for_the_event_stream()
    {
        var result = Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        Assert.Equal(Fixtures.Incident, Fields.String(result.AcceptedIncidents[0], "id"));
        Assert.Equal(Fixtures.Hans, Fields.String(result.AcceptedRegister[0], "id"));
        Assert.Equal(Fixtures.W.Order1, Fields.String(result.AcceptedEntries[0], "id"));
        Assert.Equal(Fixtures.W.TaggedIn, Fields.String(result.AcceptedEntries[^1], "id"));
    }
}
