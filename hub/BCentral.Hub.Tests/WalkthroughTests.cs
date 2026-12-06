using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using Xunit;

namespace BCentral.Hub.Tests;

// The acceptance of the task: contract/examples/walkthrough.json goes in, comes back the same,
// and goes in a second time as known.
public sealed class WalkthroughTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void Importing_the_walkthrough_twice_accepts_15_then_knows_15()
    {
        var first = Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        Assert.Equal(15, first.Accepted);
        Assert.Equal(0, first.Known);
        Assert.Empty(first.Rejected);
        Assert.Single(first.AcceptedIncidents);
        Assert.Single(first.AcceptedRegister);
        Assert.Equal(13, first.AcceptedEntries.Count);

        var second = Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        Assert.Equal(0, second.Accepted);
        Assert.Equal(15, second.Known);
        Assert.Empty(second.Rejected);
    }

    [Fact]
    public void Round_trip_import_summary_since_returns_the_entries_identical()
    {
        var walkthrough = Fixtures.Walkthrough();
        Union.Import(temp.Store, Fixtures.Tenant, walkthrough);

        var summary = temp.Store.Summary(Fixtures.Tenant);
        var watermark = Assert.Single(summary.Devices);
        Assert.Equal(Fixtures.Device, watermark.DeviceId);
        Assert.Equal(13, watermark.MaxSeq);
        Assert.Equal("2026-10-28T18:00:00Z", summary.IncidentsUpdatedAt);
        Assert.Equal("2026-10-28T18:05:00Z", summary.RegisterUpdatedAt);
        Assert.Null(summary.DevicesUpdatedAt);

        var page = temp.Store.Since(Fixtures.Tenant, Fixtures.Device, 0, 500);
        Assert.NotNull(page);
        Assert.Null(page.NextSeq);
        var expected = walkthrough["entries"]!.AsArray().Select(node => Canonical.Serialize(node)).ToList();
        var actual = page.Entries.Select(entry => Canonical.Serialize(entry)).ToList();
        Assert.Equal(expected, actual);

        // The envelope rebuilt from the store is the walkthrough, object for object.
        var incidents = temp.Store.AllIncidents(Fixtures.Tenant);
        var register = temp.Store.AllRegisterEntries(Fixtures.Tenant);
        Assert.Equal(Canonical.Serialize(walkthrough["incidents"]), Canonical.Serialize(new JsonArray(incidents.ToArray<JsonNode>())));
        Assert.Equal(Canonical.Serialize(walkthrough["register"]), Canonical.Serialize(new JsonArray(register.ToArray<JsonNode>())));
        var rebuilt = Fixtures.Envelope(Fixtures.Device, incidents, register, page.Entries);
        rebuilt["exportedAt"] = walkthrough["exportedAt"]!.DeepClone();
        Assert.Equal(Canonical.Serialize(walkthrough), Canonical.Serialize(rebuilt));
        Fixtures.Validator.Assert(Core.Validation.SchemaShape.Envelope, rebuilt);
    }

    [Fact]
    public void Since_pages_by_deviceSeq_and_ends_with_a_null_nextSeq()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());

        var first = temp.Store.Since(Fixtures.Tenant, Fixtures.Device, 0, 4)!;
        Assert.Equal([1L, 2L, 3L, 4L], first.Entries.Select(e => Fields.RequireInteger(e, "deviceSeq")));
        Assert.Equal(4, first.NextSeq);
        var second = temp.Store.Since(Fixtures.Tenant, Fixtures.Device, first.NextSeq!.Value, 4)!;
        Assert.Equal([5L, 6L, 7L, 8L], second.Entries.Select(e => Fields.RequireInteger(e, "deviceSeq")));
        var third = temp.Store.Since(Fixtures.Tenant, Fixtures.Device, second.NextSeq!.Value, 4)!;
        Assert.Equal([9L, 10L, 11L, 12L], third.Entries.Select(e => Fields.RequireInteger(e, "deviceSeq")));
        Assert.Equal(12, third.NextSeq);
        var fourth = temp.Store.Since(Fixtures.Tenant, Fixtures.Device, third.NextSeq!.Value, 4)!;
        Assert.Equal([13L], fourth.Entries.Select(e => Fields.RequireInteger(e, "deviceSeq")));
        Assert.Null(fourth.NextSeq);

        // Exactly a page's worth: the end, no phantom next page.
        var exact = temp.Store.Since(Fixtures.Tenant, Fixtures.Device, 10, 3)!;
        Assert.Equal(3, exact.Entries.Count);
        Assert.Null(exact.NextSeq);

        // A device the tenant does not hold: null (the route answers 404).
        Assert.Null(temp.Store.Since(Fixtures.Tenant, "01JB8ZK3QX9V2M4N6P8R0T2W00", 0, 10));
    }

    [Fact]
    public void The_stored_text_keeps_danish_letters_as_typed()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var order = temp.Store.Entry(Fixtures.Tenant, Fixtures.W.Order1)!;
        Assert.Equal("Meld status for Nørregade", Fields.String(order, "text"));
        var hans = temp.Store.RegisterEntry(Fixtures.Tenant, Fixtures.Hans)!;
        Assert.Equal("Nørregade", Fields.String(hans, "street"));
        Assert.Single(temp.Store.RegisterEntriesByStreet(Fixtures.Tenant, "Nørregade"));
        Assert.Single(temp.Store.RegisterEntriesByPublicKey(Fixtures.Tenant, Fields.RequireString(hans, "publicKey")));
    }

    [Fact]
    public void Reads_by_incident_refersTo_counterparty_and_dedupeKey()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        Assert.Equal(13, temp.Store.EntriesForIncident(Fixtures.Tenant, Fixtures.Incident).Count);
        Assert.Equal(
            [Fixtures.W.Order1Pending, Fixtures.W.Order1Sent, Fixtures.W.Order1Delivered],
            temp.Store.EntriesReferringTo(Fixtures.Tenant, Fixtures.W.Order1).Select(e => Fields.String(e, "id")));
        // The order, the reply, the courier record, the assignment (P4-14) and the tagged message.
        Assert.Equal(5, temp.Store.EntriesForCounterparty(Fixtures.Tenant, Fixtures.Hans).Count);
        Assert.Equal(5, temp.Store.EntriesByType(Fixtures.Tenant, EntryTypes.StatusChange).Count);
        var incoming = Fixtures.WalkthroughEntry(Fixtures.W.FreeTextIn);
        var byKey = temp.Store.EntryByDedupeKey(Fixtures.Tenant, Fields.RequireString(incoming, "dedupeKey"));
        Assert.Equal(Fixtures.W.FreeTextIn, Fields.String(byKey!, "id"));
        Assert.Null(temp.Store.EntryByDedupeKey(Fixtures.Tenant, new string('0', 64)));
    }
}
