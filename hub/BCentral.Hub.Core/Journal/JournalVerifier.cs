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
        IReadOnlyList<Failure> Failures,
        IReadOnlyList<Gap> Gaps,
        IReadOnlyList<DeviceReport> Devices)
    {
        // Every entry carries a signature that verifies against a known device's key.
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
        public IEnumerable<string> Lines()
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
            yield return Ok
                ? $"ok      {Entries} entries, every signature verifies against a known device"
                : $"FAILED  {Entries} entries: {Failed} bad signature(s), {Unsigned} unsigned, {UnknownDevices} from unknown device(s)";
        }
    }

    // `devices` are Device objects (the contract's shape, or the envelope's smaller one): deviceId,
    // name, role, publicKey, previousKeys, revoked. A device named by an entry and missing here is
    // reported as such; a later entry in the list wins over an earlier one with the same id.
    public static Report Verify(IEnumerable<JsonObject> entries, IEnumerable<JsonObject> devices)
    {
        var rings = new Dictionary<string, DeviceKeyRing>(StringComparer.Ordinal);
        try
        {
            foreach (var device in devices)
            {
                var id = Fields.String(device, "deviceId");
                if (id is null)
                {
                    continue;
                }
                if (rings.TryGetValue(id, out var held))
                {
                    held.Dispose();
                }
                rings[id] = new DeviceKeyRing(device);
            }
            return Verify(entries, rings);
        }
        finally
        {
            foreach (var ring in rings.Values)
            {
                ring.Dispose();
            }
        }
    }

    private static Report Verify(IEnumerable<JsonObject> entries, IReadOnlyDictionary<string, DeviceKeyRing> rings)
    {
        var failures = new List<Failure>();
        var perDevice = new Dictionary<string, Counts>(StringComparer.Ordinal);
        var sequences = new Dictionary<string, SortedSet<long>>(StringComparer.Ordinal);
        var total = 0;
        var verified = 0;
        var unsigned = 0;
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
            if (!rings.TryGetValue(deviceId, out var ring) || ring.Keys.Count == 0)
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
                var known = rings.TryGetValue(d.Key, out var ring) && ring.Keys.Count > 0;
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
        return new Report(total, verified, failed, unsigned, unknownDevices.Count, failures, gaps, devices);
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
