using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using Xunit;

namespace BCentral.Hub.Tests;

// Union is idempotent and commutative: for generated envelopes, importing A then B holds the
// same rows as B then A, and importing A again accepts nothing. A hand-rolled generator (no
// FsCheck): a universe of valid objects for one tenant, two overlapping subsets as envelopes,
// two versions of the mutable objects with random (sometimes equal) updatedAt stamps.
public sealed class PropertyTests
{
    private const int Seeds = 40;

    [Fact]
    public void Import_A_then_B_equals_B_then_A_and_a_second_import_is_all_known()
    {
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var generator = new Generator(seed);
            var (a, b) = generator.TwoEnvelopes();

            using var ab = new TempStore();
            using var ba = new TempStore();
            var ab1 = Union.Import(ab.Store, Fixtures.Tenant, a);
            var ab2 = Union.Import(ab.Store, Fixtures.Tenant, b);
            var ba1 = Union.Import(ba.Store, Fixtures.Tenant, b);
            var ba2 = Union.Import(ba.Store, Fixtures.Tenant, a);

            var rejected = ab1.Rejected.Concat(ab2.Rejected).Concat(ba1.Rejected).Concat(ba2.Rejected).ToList();
            Assert.True(rejected.Count == 0, $"seed {seed}: a generated envelope was rejected: {string.Join("; ", rejected)}");
            Assert.Equal(Snapshot(ab), Snapshot(ba));

            // Idempotent: nothing new the second time, nothing changed.
            var before = Snapshot(ab);
            var again = Union.Import(ab.Store, Fixtures.Tenant, a);
            Assert.Equal(0, again.Accepted);
            Assert.Equal(a["incidents"]!.AsArray().Count + a["register"]!.AsArray().Count + a["entries"]!.AsArray().Count, again.Known);
            Assert.Equal(before, Snapshot(ab));
        }
    }

    // Everything the tenant holds, as canonical JSON, in a store-independent order.
    private static string Snapshot(TempStore temp)
    {
        var store = temp.Store;
        var parts = new List<string>();
        parts.AddRange(store.AllIncidents(Fixtures.Tenant).Select(Canonical.Serialize));
        parts.AddRange(store.AllRegisterEntries(Fixtures.Tenant).Select(Canonical.Serialize));
        parts.AddRange(store.AllEntries(Fixtures.Tenant).Select(Canonical.Serialize));
        var summary = store.Summary(Fixtures.Tenant);
        parts.Add(string.Join(",", summary.Devices.Select(d => d.DeviceId + ":" + d.MaxSeq)));
        parts.Add(summary.IncidentsUpdatedAt ?? "-");
        parts.Add(summary.RegisterUpdatedAt ?? "-");
        return string.Join("\n", parts);
    }

    private sealed class Generator
    {
        private readonly Random random;
        private int ids = 1000;

        public Generator(int seed)
        {
            random = new Random(seed);
        }

        public (JsonObject A, JsonObject B) TwoEnvelopes()
        {
            var devices = Enumerable.Range(0, random.Next(1, 4)).Select(_ => NextId()).ToList();
            var incidentIds = Enumerable.Range(0, random.Next(1, 3)).Select(_ => NextId()).ToList();
            var contactIds = Enumerable.Range(0, random.Next(1, 4)).Select(_ => NextId()).ToList();

            // Two versions of every mutable object; equal stamps a third of the time.
            var incidentsA = new List<JsonObject>();
            var incidentsB = new List<JsonObject>();
            foreach (var id in incidentIds)
            {
                var (first, second) = Stamps();
                incidentsA.Add(Incident(id, devices[0], first, "Incident " + random.Next(100)));
                incidentsB.Add(Incident(id, devices[0], second, "Incident " + random.Next(100)));
            }
            var registerA = new List<JsonObject>();
            var registerB = new List<JsonObject>();
            foreach (var id in contactIds)
            {
                var (first, second) = Stamps();
                var withRadio = random.Next(2) == 0;
                registerA.Add(Contact(id, devices[0], first, withRadio, "Street " + random.Next(100)));
                registerB.Add(Contact(id, devices[0], second, withRadio, "Street " + random.Next(100)));
            }

            // A universe of entries, one gap-free run per device, then two overlapping subsets.
            var universe = new List<JsonObject>();
            var seqs = devices.ToDictionary(d => d, _ => 0L);
            var messages = new List<JsonObject>();
            var count = random.Next(5, 30);
            for (var i = 0; i < count; i++)
            {
                var device = devices[random.Next(devices.Count)];
                var incident = incidentIds[random.Next(incidentIds.Count)];
                var contact = contactIds[random.Next(contactIds.Count)];
                seqs[device]++;
                var entry = RandomEntry(device, seqs[device], incident, contact, messages);
                universe.Add(entry);
                if (Fields.String(entry, "type") == EntryTypes.MessageOut)
                {
                    messages.Add(entry);
                }
            }
            var entriesA = universe.Where(_ => random.Next(3) > 0).ToList();
            var entriesB = universe.Where(_ => random.Next(3) > 0).ToList();

            return (
                Fixtures.Envelope(devices[0], incidentsA, registerA, Shuffle(entriesA)),
                Fixtures.Envelope(devices[0], incidentsB, registerB, Shuffle(entriesB)));
        }

        private (string First, string Second) Stamps()
        {
            var first = Stamp(random.Next(0, 3600));
            var second = random.Next(3) == 0 ? first : Stamp(random.Next(0, 3600));
            return (first, second);
        }

        private static string Stamp(int secondsAfterSix)
        {
            return Timestamps.Wire(new DateTimeOffset(2026, 10, 28, 18, 0, 0, TimeSpan.Zero).AddSeconds(secondsAfterSix));
        }

        private string NextId()
        {
            return Fixtures.Id(ids++);
        }

        private List<JsonObject> Shuffle(List<JsonObject> list)
        {
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
            return list;
        }

        private static JsonObject Incident(string id, string device, string updatedAt, string name)
        {
            return new JsonObject
            {
                ["id"] = id,
                ["name"] = name,
                ["createdAt"] = "2026-10-28T18:00:00Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["createdOnDevice"] = device,
                ["updatedAt"] = updatedAt,
                ["createdBy"] = "Thomas",
            };
        }

        private static JsonObject Contact(string id, string device, string updatedAt, bool withRadio, string street)
        {
            var contact = new JsonObject
            {
                ["id"] = id,
                ["label"] = "Contact " + id[^3..],
                ["street"] = street,
                ["createdAt"] = "2026-10-28T18:00:00Z",
                ["createdOnDevice"] = device,
                ["updatedAt"] = updatedAt,
            };
            if (withRadio)
            {
                // 64 lowercase hex characters, unique per id.
                contact["publicKey"] = string.Concat(id.Select(c => (c % 16).ToString("x"))).PadRight(64, '0');
                contact["origin"] = "issued";
            }
            return contact;
        }

        private JsonObject RandomEntry(string device, long seq, string incident, string contact, List<JsonObject> messages)
        {
            var entry = new JsonObject
            {
                ["id"] = NextId(),
                ["incidentId"] = incident,
                ["deviceId"] = device,
                ["deviceSeq"] = seq,
                ["timestamp"] = Stamp(random.Next(3600, 7200)),
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Thomas",
            };
            var kind = random.Next(messages.Count == 0 ? 4 : 6);
            switch (kind)
            {
                case 0:
                    entry["type"] = EntryTypes.Note;
                    entry["text"] = "Note " + random.Next(1000);
                    break;
                case 1:
                    entry["type"] = EntryTypes.MessageOut;
                    entry["transport"] = Transports.Mesh;
                    entry["counterpartyId"] = contact;
                    entry["text"] = "Meld status " + random.Next(1000);
                    break;
                case 2:
                    entry["type"] = EntryTypes.MessageOut;
                    entry["transport"] = Transports.Courier;
                    entry["counterpartyId"] = contact;
                    entry["text"] = "Pumpe " + random.Next(1000);
                    break;
                case 3:
                    entry["type"] = EntryTypes.MessageIn;
                    entry["transport"] = Transports.Mesh;
                    entry["counterpartyId"] = contact;
                    entry["text"] = "Alle ok " + random.Next(1000);
                    entry["dedupeKey"] = Hex64(random.Next());
                    break;
                case 4:
                    entry["type"] = EntryTypes.StatusChange;
                    entry["refersTo"] = Fields.RequireString(messages[random.Next(messages.Count)], "id");
                    entry["newStatus"] = new[] { Statuses.Sent, Statuses.Delivered, Statuses.GivenUp }[random.Next(3)];
                    break;
                default:
                    entry["type"] = EntryTypes.Point;
                    entry["refersTo"] = Fields.RequireString(messages[random.Next(messages.Count)], "id");
                    entry["text"] = "Follow up " + random.Next(1000);
                    break;
            }
            return entry;
        }

        private static string Hex64(int n)
        {
            return n.ToString("x8").PadLeft(64, '0');
        }
    }
}
