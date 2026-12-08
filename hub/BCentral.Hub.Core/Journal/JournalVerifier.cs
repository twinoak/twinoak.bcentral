using System.Text.Json.Nodes;

namespace BCentral.Hub.Core.Journal;

// Checks a journal after the fact (P4-16): every entry's signature against the keys of the
// device it names, the way the hub checks on ingest, plus the gap-free deviceSeq run per device
// that lets a reader see whether anything is missing. One function for `bcentral verify
// <export.json>` (the devices from the envelope's `devices` array, and the store's when asked),
// `bcentral verify --store` and `GET /box/verify-journal` (the hub's own entries and devices).
// The report names ids and reasons, never a signature or a text.
public static class JournalVerifier
{
    public const string ReasonBadSignature = "bad_signature";
    public const string ReasonUnsigned = "unsigned";
    public const string ReasonUnknownDevice = "unknown_device";

    public sealed record Failure(string Id, string DeviceId, long DeviceSeq, string Reason);

    public sealed record Gap(string DeviceId, long AfterSeq, long BeforeSeq);

    public sealed record DeviceReport(string DeviceId, string Name, string Role, bool Known, bool Revoked, int Entries, int Verified, int Failed, int Unsigned, long MaxSeq);

    public sealed record Report(
        int Entries,
        int Verified,
        int Failed,
        int Unsigned,
        int UnknownDevices,
        int SignedByRevoked,
        IReadOnlyList<Failure> Failures,
        IReadOnlyList<Gap> Gaps,
        IReadOnlyList<DeviceReport> Devices)
    {
        // Every entry carries a signature that verifies against a known device's key. An entry
        // of a since-revoked device is among the verified ones (docs/open-questions.md 3.10: the
        // key is kept, what it signed before still verifies) and is counted in SignedByRevoked
        // beside them; it does not make the journal fail.
        public bool Ok => Failed == 0 && Unsigned == 0 && UnknownDevices == 0;

        public JsonObject ToJson(DateTimeOffset at)
        {
            return new JsonObject
            {
                ["at"] = Timestamps.Wire(at),
                ["ok"] = Ok,
                ["entries"] = Entries,
                ["verified"] = Verified,
                ["failed"] = Failed,
                ["unsigned"] = Unsigned,
                ["unknownDevices"] = UnknownDevices,
                ["signedByRevoked"] = SignedByRevoked,
                ["failures"] = new JsonArray(Failures.Select(f => (JsonNode)new JsonObject
                {
                    ["id"] = f.Id,
                    ["deviceId"] = f.DeviceId,
                    ["deviceSeq"] = f.DeviceSeq,
                    ["reason"] = f.Reason,
                }).ToArray()),
                ["gaps"] = new JsonArray(Gaps.Select(g => (JsonNode)new JsonObject
                {
                    ["deviceId"] = g.DeviceId,
                    ["afterSeq"] = g.AfterSeq,
                    ["beforeSeq"] = g.BeforeSeq,
                }).ToArray()),
                ["devices"] = new JsonArray(Devices.Select(d => (JsonNode)new JsonObject
                {
                    ["deviceId"] = d.DeviceId,
                    ["name"] = d.Name,
                    ["role"] = d.Role,
                    ["known"] = d.Known,
                    ["revoked"] = d.Revoked,
                    ["entries"] = d.Entries,
                    ["verified"] = d.Verified,
                    ["failed"] = d.Failed,
                    ["unsigned"] = d.Unsigned,
                    ["maxSeq"] = d.MaxSeq,
                }).ToArray()),
            };
        }

        // The CLI's lines: one per device, then the failures, then the gaps, then the verdict.
        // `scopedExport`: the file holds drills only (the app's export of a drill), so a gap in
        // a device's run may be an entry of another incident and not a missing one — said in a
        // line of its own before the verdict (P5-10; P4-16's follow-up).
        public IEnumerable<string> Lines(bool scopedExport = false)
        {
            foreach (var device in Devices)
            {
                var state = !device.Known ? "no key" : device.Revoked ? "revoked" : "known";
                var role = device.Role.Length == 0 ? "?" : device.Role;
                yield return $"device  {device.DeviceId}  {device.Name} ({role}, {state}): {device.Entries} entries, {device.Verified} verified, {device.Failed} failed, {device.Unsigned} unsigned, up to deviceSeq {device.MaxSeq}";
            }
            foreach (var failure in Failures)
            {
                yield return $"FAIL    {failure.Id}  device {failure.DeviceId} deviceSeq {failure.DeviceSeq}: {failure.Reason}";
            }
            foreach (var gap in Gaps)
            {
                yield return $"gap     device {gap.DeviceId}: deviceSeq {gap.AfterSeq} is followed by {gap.BeforeSeq}";
            }
            if (scopedExport)
            {
                yield return "scoped  scoped export: every incident in this file is a drill, so a gap above may be an entry of another incident and not a missing one";
            }
            yield return Ok
                ? $"ok      {Entries} entries, every signature verifies against a known device; {SignedByRevoked} signed by a since-revoked device"
                : $"FAILED  {Entries} entries: {Failed} bad signature(s), {Unsigned} unsigned, {UnknownDevices} from unknown device(s); {SignedByRevoked} signed by a since-revoked device";
        }
    }

    // `devices` are Device objects (the contract's shape, or the envelope's smaller one): deviceId,
    // name, role, publicKey, previousKeys, revoked. A device named by an entry and missing here is
    // reported as such; a later entry in the list wins over an earlier one with the same id.
    //
    // A device's keys are parsed once per run, when the first of its entries is met (P5-10): a
    // device that wrote nothing here costs nothing, and one that wrote ten thousand entries
    // costs one key import per key. A previous key verifies whatever its validUntil says —
    // that is a rule for a client's push, not for a verification.
    public static Report Verify(IEnumerable<JsonObject> entries, IEnumerable<JsonObject> devices)
    {
        var rows = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            if (Fields.String(device, "deviceId") is { } id)
            {
                rows[id] = device;
            }
        }
        using var rings = new Rings(rows);
        return Verify(entries, rings);
    }

    // The key rings of one run: each parsed at its first use, kept until the run ends.
    private sealed class Rings : IDisposable
    {
        private readonly IReadOnlyDictionary<string, JsonObject> rows;
        private readonly Dictionary<string, DeviceKeyRing?> parsed = new(StringComparer.Ordinal);

        public Rings(IReadOnlyDictionary<string, JsonObject> rows)
        {
            this.rows = rows;
        }

        // Null for a device the verifier holds no usable key of.
        public DeviceKeyRing? Of(string deviceId)
        {
            if (!parsed.TryGetValue(deviceId, out var ring))
            {
                ring = rows.TryGetValue(deviceId, out var row) ? new DeviceKeyRing(row) : null;
                if (ring is not null && ring.Keys.Count == 0)
                {
                    ring.Dispose();
                    ring = null;
                }
                parsed[deviceId] = ring;
            }
            return ring;
        }

        public void Dispose()
        {
            foreach (var ring in parsed.Values)
            {
                ring?.Dispose();
            }
        }
    }

    private static Report Verify(IEnumerable<JsonObject> entries, Rings rings)
    {
        var failures = new List<Failure>();
        var perDevice = new Dictionary<string, Counts>(StringComparer.Ordinal);
        var sequences = new Dictionary<string, SortedSet<long>>(StringComparer.Ordinal);
        var total = 0;
        var verified = 0;
        var unsigned = 0;
        var signedByRevoked = 0;
        var unknownDevices = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var id = Fields.String(entry, "id") ?? "";
            var deviceId = Fields.String(entry, "deviceId") ?? "";
            var seq = Fields.Integer(entry, "deviceSeq") ?? 0;
            total++;
            if (!perDevice.TryGetValue(deviceId, out var counts))
            {
                counts = new Counts();
                perDevice[deviceId] = counts;
                sequences[deviceId] = [];
            }
            counts.Entries++;
            counts.MaxSeq = Math.Max(counts.MaxSeq, seq);
            sequences[deviceId].Add(seq);

            var signature = Fields.String(entry, Signing.SignatureField);
            var ring = rings.Of(deviceId);
            if (ring is null)
            {
                unknownDevices.Add(deviceId);
                counts.Failed++;
                failures.Add(new Failure(id, deviceId, seq, ReasonUnknownDevice));
                continue;
            }
            if (signature is null)
            {
                unsigned++;
                counts.Unsigned++;
                failures.Add(new Failure(id, deviceId, seq, ReasonUnsigned));
                continue;
            }
            if (Signing.VerifyEntry(entry, ring.Keys))
            {
                verified++;
                counts.Verified++;
                if (ring.Revoked)
                {
                    // Counted as verified — the signature is the device's — and counted again
                    // here: the device has since been revoked, and a reader may want to look.
                    signedByRevoked++;
                }
            }
            else
            {
                counts.Failed++;
                failures.Add(new Failure(id, deviceId, seq, ReasonBadSignature));
            }
        }

        var gaps = new List<Gap>();
        foreach (var (deviceId, seqs) in sequences.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            long previous = 0;
            foreach (var seq in seqs)
            {
                if (seq > previous + 1)
                {
                    gaps.Add(new Gap(deviceId, previous, seq));
                }
                previous = seq;
            }
        }

        var devices = perDevice
            .OrderBy(d => d.Key, StringComparer.Ordinal)
            .Select(d =>
            {
                var ring = rings.Of(d.Key);
                var known = ring is not null;
                return new DeviceReport(
                    d.Key,
                    known ? ring!.Name : d.Key,
                    known ? ring!.Role : "",
                    known,
                    known && ring!.Revoked,
                    d.Value.Entries,
                    d.Value.Verified,
                    d.Value.Failed,
                    d.Value.Unsigned,
                    d.Value.MaxSeq);
            })
            .ToList();

        var failed = failures.Count(f => f.Reason == ReasonBadSignature);
        return new Report(total, verified, failed, unsigned, unknownDevices.Count, signedByRevoked, failures, gaps, devices);
    }

    private sealed class Counts
    {
        public int Entries;
        public int Verified;
        public int Failed;
        public int Unsigned;
        public long MaxSeq;
    }
}
