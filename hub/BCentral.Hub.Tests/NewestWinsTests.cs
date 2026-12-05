using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Store;
using Xunit;

namespace BCentral.Hub.Tests;

// The updatedAt rule for incidents and the register (sync-protocol.md, "Incidents, the register
// and the devices"), and the drill flag that is fixed at creation.
public sealed class NewestWinsTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    private static JsonObject Hans(string updatedAt, string? street = "Nørregade")
    {
        var entry = Fixtures.Walkthrough()["register"]![0]!.DeepClone().AsObject();
        entry["updatedAt"] = updatedAt;
        if (street is null)
        {
            entry.Remove("street");
        }
        else
        {
            entry["street"] = street;
        }
        return entry;
    }

    private static JsonObject Incident(string updatedAt, string name = "Strømsvigt 28. oktober", bool? drill = null)
    {
        var incident = Fixtures.Walkthrough()["incidents"]![0]!.DeepClone().AsObject();
        incident["updatedAt"] = updatedAt;
        incident["name"] = name;
        if (drill is not null)
        {
            incident["drill"] = drill;
        }
        return incident;
    }

    private UpsertOutcome Upsert(JsonObject registerEntry)
    {
        return temp.Store.Transact(w => w.UpsertRegisterEntry(Fixtures.Tenant, registerEntry));
    }

    private UpsertOutcome UpsertIncident(JsonObject incident)
    {
        return temp.Store.Transact(w => w.UpsertIncident(Fixtures.Tenant, incident));
    }

    [Fact]
    public void A_newer_updatedAt_replaces_an_older_one_is_known()
    {
        Assert.Equal(UpsertOutcome.Accepted, Upsert(Hans("2026-10-28T18:05:00Z")));
        Assert.Equal(UpsertOutcome.Known, Upsert(Hans("2026-10-28T18:00:00Z", "Søndergade")));
        Assert.Equal("Nørregade", Fields.String(temp.Store.RegisterEntry(Fixtures.Tenant, Fixtures.Hans)!, "street"));

        Assert.Equal(UpsertOutcome.Accepted, Upsert(Hans("2026-10-28T18:10:00Z", "Søndergade")));
        Assert.Equal("Søndergade", Fields.String(temp.Store.RegisterEntry(Fixtures.Tenant, Fixtures.Hans)!, "street"));
        Assert.Single(temp.Store.RegisterEntriesByStreet(Fixtures.Tenant, "Søndergade"));
        Assert.Empty(temp.Store.RegisterEntriesByStreet(Fixtures.Tenant, "Nørregade"));
    }

    [Fact]
    public void The_same_version_again_is_known()
    {
        Assert.Equal(UpsertOutcome.Accepted, Upsert(Hans("2026-10-28T18:05:00Z")));
        Assert.Equal(UpsertOutcome.Known, Upsert(Hans("2026-10-28T18:05:00Z")));
        Assert.Equal(UpsertOutcome.Accepted, UpsertIncident(Incident("2026-10-28T18:00:00Z")));
        Assert.Equal(UpsertOutcome.Known, UpsertIncident(Incident("2026-10-28T18:00:00Z")));
    }

    [Fact]
    public void Timestamps_compare_as_instants()
    {
        Assert.Equal(UpsertOutcome.Accepted, Upsert(Hans("2026-10-28T18:05:00Z")));
        // The same moment spelled with an offset: not newer; the tiebreak decides. "2026-10-28T20:05:00+02:00"
        // canonicalises higher than "2026-10-28T18:05:00Z" ('2' > '1' at the differing position).
        Assert.Equal(UpsertOutcome.Accepted, Upsert(Hans("2026-10-28T20:05:00+02:00")));
        // And a moment one second earlier spelled with an offset is older, whatever the string order.
        Assert.Equal(UpsertOutcome.Known, Upsert(Hans("2026-10-28T20:04:59+02:00", "Søndergade")));
    }

    [Fact]
    public void Equal_updatedAt_is_decided_by_the_canonical_form_in_both_orders()
    {
        var a = Hans("2026-10-28T18:05:00Z", "Agade");
        var b = Hans("2026-10-28T18:05:00Z", "Bgade");
        var winner = NewestWins.Pick(a, b);
        Assert.Equal("Bgade", Fields.String(winner, "street"));
        Assert.Same(winner, NewestWins.Pick(b, a));

        Assert.Equal(UpsertOutcome.Accepted, Upsert(a));
        Assert.Equal(UpsertOutcome.Accepted, Upsert(b));
        Assert.Equal("Bgade", Fields.String(temp.Store.RegisterEntry(Fixtures.Tenant, Fixtures.Hans)!, "street"));
        // The loser, offered again, is known.
        Assert.Equal(UpsertOutcome.Known, Upsert(a));

        using var other = new TempStore();
        Assert.Equal(UpsertOutcome.Accepted, other.Store.Transact(w => w.UpsertRegisterEntry(Fixtures.Tenant, b)));
        Assert.Equal(UpsertOutcome.Known, other.Store.Transact(w => w.UpsertRegisterEntry(Fixtures.Tenant, a)));
        Assert.Equal("Bgade", Fields.String(other.Store.RegisterEntry(Fixtures.Tenant, Fixtures.Hans)!, "street"));
    }

    [Fact]
    public void A_version_that_flips_the_drill_flag_is_refused()
    {
        Assert.Equal(UpsertOutcome.Accepted, UpsertIncident(Incident("2026-10-28T18:00:00Z")));
        Assert.Equal(UpsertOutcome.DrillChanged, UpsertIncident(Incident("2026-10-28T19:00:00Z", drill: true)));
        // Absent and false are the same flag.
        Assert.Equal(UpsertOutcome.Accepted, UpsertIncident(Incident("2026-10-28T19:00:00Z", "Renamed", drill: false)));
        Assert.Equal("Renamed", Fields.String(temp.Store.Incident(Fixtures.Tenant, Fixtures.Incident)!, "name"));

        // Through the merge it reads as invalid_schema at /drill.
        var envelope = Fixtures.Envelope(Fixtures.Device, [Incident("2026-10-28T20:00:00Z", drill: true)], [], []);
        var result = Union.Import(temp.Store, Fixtures.Tenant, envelope);
        var rejected = Assert.Single(result.Rejected);
        Assert.Equal(RejectKinds.Incident, rejected.Kind);
        Assert.Equal(RejectReasons.InvalidSchema, rejected.Reason);
        Assert.Equal("/drill", rejected.Pointer);
    }

    [Fact]
    public void An_invalid_incident_or_register_entry_is_rejected_with_its_pointer()
    {
        var incident = Incident("2026-10-28T18:00:00Z");
        incident.Remove("createdBy");
        var hans = Hans("2026-10-28T18:05:00Z");
        hans.Remove("origin");
        var result = Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Envelope(Fixtures.Device, [incident], [hans], []));
        Assert.Equal(0, result.Accepted);
        Assert.Equal(2, result.Rejected.Count);
        Assert.Equal("/createdBy", result.Rejected[0].Pointer);
        Assert.Equal(RejectKinds.Incident, result.Rejected[0].Kind);
        Assert.Equal("/origin", result.Rejected[1].Pointer);
        Assert.Equal(RejectKinds.Register, result.Rejected[1].Kind);
    }

    [Fact]
    public void Since_pages_by_updatedAt_then_id_and_a_since_time_is_strict()
    {
        var walkthrough = Fixtures.Walkthrough();
        var hans = (JsonObject)walkthrough["register"]![0]!;
        var entries = new List<JsonObject>();
        for (var i = 0; i < 5; i++)
        {
            var entry = Fields.Clone(hans);
            entry["id"] = Fixtures.Id(i);
            entry.Remove("publicKey");
            entry.Remove("origin");
            entry["updatedAt"] = i < 3 ? "2026-10-28T18:00:00Z" : $"2026-10-28T18:0{i}:00Z";
            entries.Add(entry);
        }
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Envelope(Fixtures.Device, [], entries, []));

        var first = temp.Store.RegisterSince(Fixtures.Tenant, null, 2);
        Assert.Equal([Fixtures.Id(0), Fixtures.Id(1)], first.Items.Select(e => Fields.String(e, "id")));
        Assert.NotNull(first.Next);
        var second = temp.Store.RegisterSince(Fixtures.Tenant, null, 2, first.Next);
        Assert.Equal([Fixtures.Id(2), Fixtures.Id(3)], second.Items.Select(e => Fields.String(e, "id")));
        var third = temp.Store.RegisterSince(Fixtures.Tenant, null, 2, second.Next);
        Assert.Equal([Fixtures.Id(4)], third.Items.Select(e => Fields.String(e, "id")));
        Assert.Null(third.Next);

        // Strictly after 18:00: the three stamped 18:00 are not returned.
        var since = temp.Store.RegisterSince(Fixtures.Tenant, "2026-10-28T18:00:00Z", 10);
        Assert.Equal([Fixtures.Id(3), Fixtures.Id(4)], since.Items.Select(e => Fields.String(e, "id")));
        Assert.Null(since.Next);
        // The same instant with an offset reads the same.
        Assert.Equal(2, temp.Store.RegisterSince(Fixtures.Tenant, "2026-10-28T20:00:00+02:00", 10).Items.Count);

        Assert.Throws<ArgumentException>(() => temp.Store.RegisterSince(Fixtures.Tenant, null, 2, "not-a-cursor"));
        Assert.Empty(temp.Store.IncidentsSince(Fixtures.Tenant, null, 10).Items);
    }
}
