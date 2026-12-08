using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using Xunit;

namespace BCentral.Hub.Tests;

// Signed entries in Core (P4-16): the signature over the canonical form, the round trip with the
// browser's WebCrypto through the shared fixture, a modified entry, a wrong key, a previous key,
// the ingest rule, the hub's own entries, and the verifier over the walkthrough re-signed by a
// test key — passing, then failing on one changed byte.
public sealed class SignatureTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    public static string SignedEntryPath => Path.Combine(Fixtures.ContractDirectory, "examples", "jcs", "signed-entry.json");

    public static JsonObject SignedFixture()
    {
        return Fields.ParseObject(File.ReadAllText(SignedEntryPath));
    }

    // The walkthrough's device as a verifier sees it: the fixture's key under the walkthrough's id.
    // `previous` are the keys a re-enrolment replaced, each with the validUntil below (P5-10).
    public static JsonObject WalkthroughDevice(JsonObject publicKey, params JsonObject[] previous)
    {
        var device = new JsonObject
        {
            ["deviceId"] = Fixtures.Device,
            ["name"] = "Thomas' laptop",
            ["role"] = "staff",
            ["publicKey"] = Fields.Clone(publicKey),
        };
        if (previous.Length > 0)
        {
            device["previousKeys"] = new JsonArray(previous.Select(key =>
            {
                var replaced = Fields.Clone(key);
                replaced[Signing.ValidUntilField] = PreviousValidUntil;
                return (JsonNode)replaced;
            }).ToArray());
        }
        return device;
    }

    // A rotation at 2026-12-01T12:00:00Z plus seven days.
    public const string PreviousValidUntil = "2026-12-08T12:00:00.000Z";

    private static DateTimeOffset At(string text)
    {
        return Timestamps.Parse(text);
    }

    // An empty export that carries `device`: the schema's word on the device shape.
    private static JsonObject ExportWith(JsonObject device)
    {
        var envelope = Fixtures.Envelope(Fixtures.Device, [], [], []);
        envelope["devices"] = new JsonArray(Fields.Clone(device));
        return envelope;
    }

    // The walkthrough with every entry signed by `key`.
    public static JsonObject SignedWalkthrough(ECDsa key)
    {
        var envelope = Fixtures.Walkthrough();
        foreach (var node in envelope["entries"]!.AsArray())
        {
            var entry = (JsonObject)node!;
            entry[Signing.SignatureField] = Signing.SignEntry(key, entry);
        }
        return envelope;
    }

    [Fact]
    public void The_entry_the_browser_signed_verifies_here_and_the_canonical_form_agrees()
    {
        var fixture = SignedFixture();
        var entry = (JsonObject)fixture["entry"]!;
        var publicKey = (JsonObject)fixture["publicKey"]!;
        Assert.Equal(Fields.RequireString(fixture, "canonical"), System.Text.Encoding.UTF8.GetString(Signing.EntryBytes(entry)));
        Assert.Matches("^[A-Za-z0-9_-]{86}$", Fields.RequireString(entry, "signature"));
        using var key = Signing.FromJwk(publicKey)!;
        Assert.True(Signing.VerifyEntry(entry, [key]));
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.JournalEntry, entry));

        // Signed here with the fixture's private key: a different signature (ECDSA is randomised)
        // that verifies against the same public key, as the app's test checks the other way round.
        using var privateKey = Signing.FromPrivateJwk((JsonObject)fixture["privateKey"]!);
        var again = Fields.Clone(entry);
        again[Signing.SignatureField] = Signing.SignEntry(privateKey, again);
        Assert.NotEqual(Fields.String(entry, "signature"), Fields.String(again, "signature"));
        Assert.True(Signing.VerifyEntry(again, [key]));
    }

    [Fact]
    public void A_modified_entry_a_wrong_key_and_a_tampered_signature_fail_and_a_previous_key_passes()
    {
        using var old = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var entry = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        entry[Signing.SignatureField] = Signing.SignEntry(old, entry);
        Assert.True(Signing.VerifyEntry(entry, [old]));
        Assert.False(Signing.VerifyEntry(entry, [stranger]));
        Assert.False(Signing.VerifyEntry(entry, [current]));
        // The device re-enrolled: its row carries the new key and the old one in previousKeys.
        using var ring = new DeviceKeyRing(WalkthroughDevice(Signing.ToJwk(current), Signing.ToJwk(old)));
        Assert.Equal(2, ring.Keys.Count);
        Assert.True(Signing.VerifyEntry(entry, ring.Keys));

        var modified = Fields.Clone(entry);
        modified["text"] = Fields.RequireString(entry, "text") + ".";
        Assert.False(Signing.VerifyEntry(modified, ring.Keys));
        var renumbered = Fields.Clone(entry);
        renumbered["deviceSeq"] = 7;
        Assert.False(Signing.VerifyEntry(renumbered, ring.Keys));
        var tampered = Fields.Clone(entry);
        var signature = Fields.RequireString(entry, "signature");
        tampered[Signing.SignatureField] = signature[..10] + (signature[10] == 'A' ? 'B' : 'A') + signature[11..];
        Assert.False(Signing.VerifyEntry(tampered, ring.Keys));
        var unsigned = Fields.Clone(entry);
        unsigned.Remove("signature");
        Assert.False(Signing.VerifyEntry(unsigned, ring.Keys));
        // Not base64url of 64 bytes: refused without a cryptographic call.
        var short1 = Fields.Clone(entry);
        short1[Signing.SignatureField] = "AQ";
        Assert.False(Signing.VerifyEntry(short1, ring.Keys));
    }

    [Fact]
    public void The_ingest_rule_is_bad_signature_signature_required_or_nothing()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ring = new DeviceKeyRing(WalkthroughDevice(Signing.ToJwk(key)));
        var signed = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        signed[Signing.SignatureField] = Signing.SignEntry(key, signed);
        var unsigned = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        var wrong = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        wrong[Signing.SignatureField] = Signing.SignEntry(other, wrong);

        Assert.Null(Signatures.Judge(signed, ring, required: true));
        Assert.Null(Signatures.Judge(signed, ring, required: false));
        Assert.Equal(RejectReasons.SignatureRequired, Signatures.Judge(unsigned, ring, required: true));
        Assert.Null(Signatures.Judge(unsigned, ring, required: false));
        // A signature that is there must verify, whatever the flag says.
        Assert.Equal(RejectReasons.BadSignature, Signatures.Judge(wrong, ring, required: true));
        Assert.Equal(RejectReasons.BadSignature, Signatures.Judge(wrong, ring, required: false));
    }

    // P5-10 (docs/open-questions.md 3.8): the key a re-enrolment replaced is taken from a client
    // until its validUntil — day 6 of 7 — and refused key_rotated after it — day 8; a hub's
    // push (no clock asked) and the verifier take it for ever.
    [Fact]
    public void A_previous_key_passes_the_ingest_rule_until_validUntil_and_is_key_rotated_after()
    {
        using var old = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var device = WalkthroughDevice(Signing.ToJwk(current), Signing.ToJwk(old));
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.Envelope, ExportWith(device)));
        using var ring = new DeviceKeyRing(device);
        Assert.Equal(At(PreviousValidUntil), Assert.Single(ring.Previous).ValidUntil);

        var byOld = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        byOld[Signing.SignatureField] = Signing.SignEntry(old, byOld);
        var byCurrent = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        byCurrent[Signing.SignatureField] = Signing.SignEntry(current, byCurrent);
        var byStranger = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        byStranger[Signing.SignatureField] = Signing.SignEntry(stranger, byStranger);

        var day6 = At("2026-12-07T12:00:00Z");
        var lastMoment = At(PreviousValidUntil);
        var justAfter = lastMoment + TimeSpan.FromMilliseconds(1);
        var day8 = At("2026-12-09T12:00:00Z");
        Assert.Null(Signatures.Judge(byOld, ring, required: true, day6));
        Assert.Null(Signatures.Judge(byOld, ring, required: true, lastMoment));
        Assert.Equal(RejectReasons.KeyRotated, Signatures.Judge(byOld, ring, required: true, justAfter));
        Assert.Equal(RejectReasons.KeyRotated, Signatures.Judge(byOld, ring, required: true, day8));
        // The flag is about unsigned entries; a signature that is there is judged either way.
        Assert.Equal(RejectReasons.KeyRotated, Signatures.Judge(byOld, ring, required: false, day8));
        // The current key has no end, and a key the device never had is bad_signature, not
        // key_rotated, whatever the day.
        Assert.Null(Signatures.Judge(byCurrent, ring, required: true, day8));
        Assert.Equal(RejectReasons.BadSignature, Signatures.Judge(byStranger, ring, required: true, day6));
        Assert.Equal(RejectReasons.BadSignature, Signatures.Judge(byStranger, ring, required: true, day8));
        // A hub's push asks no clock: the hub that took the entry from its client did.
        Assert.Null(Signatures.Judge(byOld, ring, required: true));
        // The verifier: validUntil is not a verification rule.
        var report = JournalVerifier.Verify([byOld], [device]);
        Assert.True(report.Ok);
        Assert.Equal(1, report.Verified);

        // A previous key with no validUntil (a row that predates the rule) is refused from a
        // client, never guessed at.
        var undated = WalkthroughDevice(Signing.ToJwk(current), Signing.ToJwk(old));
        ((JsonObject)undated["previousKeys"]![0]!).Remove(Signing.ValidUntilField);
        using var undatedRing = new DeviceKeyRing(undated);
        Assert.Equal(RejectReasons.KeyRotated, Signatures.Judge(byOld, undatedRing, required: true, day6));
        Assert.NotNull(Fixtures.Validator.Check(Core.Validation.SchemaShape.Envelope, ExportWith(undated)));
    }

    // P5-10 (docs/open-questions.md 3.10): a revoked device's entries verify and are counted
    // beside the verified ones as signed by a since-revoked device.
    [Fact]
    public void The_verifier_counts_the_entries_signed_by_a_since_revoked_device()
    {
        var fixture = SignedFixture();
        using var key = Signing.FromPrivateJwk((JsonObject)fixture["privateKey"]!);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var entries = SignedWalkthrough(key)["entries"]!.AsArray().Select(e => (JsonObject)e!).ToList();
        // Three entries of a second device that is still in good standing.
        var other = new JsonObject { ["deviceId"] = Fixtures.Id(2), ["name"] = "Anne's iPad", ["role"] = "staff", ["publicKey"] = Signing.ToJwk(otherKey), ["revoked"] = false };
        for (var seq = 1; seq <= 3; seq++)
        {
            var entry = Fields.Clone(entries.First(e => Fields.String(e, "id") == Fixtures.W.Note));
            entry["id"] = Fixtures.Id(10 + seq);
            entry["deviceId"] = Fixtures.Id(2);
            entry["deviceSeq"] = seq;
            entry[Signing.SignatureField] = Signing.SignEntry(otherKey, entry);
            entries.Add(entry);
        }
        var device = WalkthroughDevice((JsonObject)fixture["publicKey"]!);

        var standing = JournalVerifier.Verify(entries, [device, other]);
        Assert.True(standing.Ok);
        Assert.Equal(16, standing.Verified);
        Assert.Equal(0, standing.SignedByRevoked);
        Assert.Contains("; 0 signed by a since-revoked device", standing.Lines().Last(), StringComparison.Ordinal);

        // The walkthrough's device is revoked afterwards: its key is kept, its thirteen entries
        // verify, the journal is ok, and the count says thirteen.
        device["revoked"] = true;
        var report = JournalVerifier.Verify(entries, [device, other]);
        Assert.True(report.Ok);
        Assert.Equal(16, report.Entries);
        Assert.Equal(16, report.Verified);
        Assert.Equal(13, report.SignedByRevoked);
        Assert.Empty(report.Failures);
        Assert.True(report.Devices.Single(d => d.DeviceId == Fixtures.Device).Revoked);
        Assert.False(report.Devices.Single(d => d.DeviceId == Fixtures.Id(2)).Revoked);
        Assert.Contains(report.Lines(), line => line.StartsWith("device  " + Fixtures.Device, StringComparison.Ordinal) && line.Contains("revoked", StringComparison.Ordinal));
        Assert.StartsWith("ok      16 entries", report.Lines().Last(), StringComparison.Ordinal);
        Assert.EndsWith("; 13 signed by a since-revoked device", report.Lines().Last(), StringComparison.Ordinal);
        var json = report.ToJson(At("2026-12-08T12:00:00Z"));
        Assert.True(json["ok"]!.GetValue<bool>());
        Assert.Equal(13, json["signedByRevoked"]!.GetValue<int>());

        // An entry of the revoked device that does not verify is a failure and nothing else:
        // the count is of entries that verify.
        var tampered = entries.Select(Fields.Clone).ToList();
        tampered.First(e => Fields.String(e, "id") == Fixtures.W.Note)["text"] = "changed";
        var failed = JournalVerifier.Verify(tampered, [device, other]);
        Assert.False(failed.Ok);
        Assert.Equal(1, failed.Failed);
        Assert.Equal(12, failed.SignedByRevoked);
        Assert.Contains("1 bad signature(s), 0 unsigned, 0 from unknown device(s); 12 signed by a since-revoked device", failed.Lines().Last(), StringComparison.Ordinal);
        // The scoped-export line is the CLI's to ask for, and comes before the verdict.
        var scoped = failed.Lines(scopedExport: true).ToList();
        Assert.StartsWith("scoped  scoped export", scoped[^2], StringComparison.Ordinal);
        Assert.DoesNotContain(failed.Lines(), line => line.StartsWith("scoped", StringComparison.Ordinal));
    }

    [Fact]
    public void The_hub_signs_its_own_entries_with_its_published_key()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var draft = new JsonObject
        {
            ["incidentId"] = Fixtures.Incident,
            ["timestamp"] = "2026-10-28T19:40:00Z",
            ["clockTrust"] = ClockTrusts.Unknown,
            ["operator"] = "hub",
            ["type"] = EntryTypes.Note,
            ["text"] = "written by the hub",
        };
        var stored = temp.Store.AppendHubEntry(Fixtures.Tenant, draft);
        Assert.Matches("^[A-Za-z0-9_-]{86}$", Fields.RequireString(stored, "signature"));
        using var hubKey = Signing.FromJwk(temp.Store.PublicKey)!;
        Assert.True(Signing.VerifyEntry(stored, [hubKey]));
        // The same key the identity file and the hub's device row publish, and as stored.
        Assert.Equal(Fields.Serialize(Signing.ToJwk(Signing.FromPkcs8(temp.Store.HubKey().Pkcs8PrivateKey))), Fields.Serialize(temp.Store.PublicKey));
        Assert.True(Signing.VerifyEntry(temp.Store.Entry(Fixtures.Tenant, Fields.RequireString(stored, "id"))!, [hubKey]));
        // A draft that arrives with a signature of its own is re-signed: the hub vouches for what
        // it stores, not for what it was handed.
        draft["text"] = "second";
        draft["signature"] = Fields.RequireString(stored, "signature");
        var second = temp.Store.AppendHubEntry(Fixtures.Tenant, draft);
        Assert.NotEqual(Fields.String(stored, "signature"), Fields.String(second, "signature"));
        Assert.True(Signing.VerifyEntry(second, [hubKey]));
    }

    [Fact]
    public void The_verifier_passes_the_re_signed_walkthrough_and_fails_it_on_one_changed_byte()
    {
        var fixture = SignedFixture();
        using var key = Signing.FromPrivateJwk((JsonObject)fixture["privateKey"]!);
        var envelope = SignedWalkthrough(key);
        var device = WalkthroughDevice((JsonObject)fixture["publicKey"]!);
        envelope["devices"] = new JsonArray(device);
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.Envelope, envelope));

        var entries = envelope["entries"]!.AsArray().Select(e => (JsonObject)e!).ToList();
        var report = JournalVerifier.Verify(entries, [device]);
        Assert.True(report.Ok);
        Assert.Equal(13, report.Entries);
        Assert.Equal(13, report.Verified);
        Assert.Empty(report.Failures);
        Assert.Empty(report.Gaps);
        var row = Assert.Single(report.Devices);
        Assert.Equal(Fixtures.Device, row.DeviceId);
        Assert.Equal("Thomas' laptop", row.Name);
        Assert.True(row.Known);
        Assert.Equal(13, row.MaxSeq);
        Assert.Contains("ok      13 entries", report.Lines().Last(), StringComparison.Ordinal);

        // One byte of one text changed: that entry fails, the rest stand, the verdict is FAILED.
        var tampered = entries.Select(Fields.Clone).ToList();
        var note = tampered.First(e => Fields.String(e, "id") == Fixtures.W.Note);
        var text = Fields.RequireString(note, "text");
        note["text"] = text[..^1] + (text[^1] == 'x' ? 'y' : 'x');
        var failed = JournalVerifier.Verify(tampered, [device]);
        Assert.False(failed.Ok);
        Assert.Equal(1, failed.Failed);
        Assert.Equal(12, failed.Verified);
        var failure = Assert.Single(failed.Failures);
        Assert.Equal(Fixtures.W.Note, failure.Id);
        Assert.Equal(JournalVerifier.ReasonBadSignature, failure.Reason);
        Assert.Contains(failed.Lines(), line => line.StartsWith("FAIL    " + Fixtures.W.Note, StringComparison.Ordinal));
        Assert.DoesNotContain(failed.Lines(), line => line.Contains(text, StringComparison.Ordinal));

        // The verifier's JSON is the contract's JournalVerification shape.
        var json = failed.ToJson(DateTimeOffset.Parse("2026-12-06T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(json["ok"]!.GetValue<bool>());
        Assert.Single(json["failures"]!.AsArray());
    }

    [Fact]
    public void The_verifier_reports_unsigned_entries_unknown_devices_and_gaps()
    {
        var fixture = SignedFixture();
        using var key = Signing.FromPrivateJwk((JsonObject)fixture["privateKey"]!);
        var device = WalkthroughDevice((JsonObject)fixture["publicKey"]!);
        var entries = SignedWalkthrough(key)["entries"]!.AsArray().Select(e => (JsonObject)e!).ToList();
        // One unsigned, one from a device nobody knows, one missing from the run (deviceSeq 5).
        entries.First(e => Fields.String(e, "id") == Fixtures.W.Note).Remove("signature");
        var stranger = Fields.Clone(entries[0]);
        stranger["id"] = Fixtures.Id(1);
        stranger["deviceId"] = Fixtures.Id(2);
        entries.Add(stranger);
        entries.RemoveAll(e => Fields.RequireInteger(e, "deviceSeq") == 5);

        var report = JournalVerifier.Verify(entries, [device]);
        Assert.False(report.Ok);
        Assert.Equal(13, report.Entries);
        Assert.Equal(11, report.Verified);
        Assert.Equal(0, report.Failed);
        Assert.Equal(1, report.Unsigned);
        Assert.Equal(1, report.UnknownDevices);
        Assert.Contains(report.Failures, f => f.Reason == JournalVerifier.ReasonUnsigned && f.Id == Fixtures.W.Note);
        Assert.Contains(report.Failures, f => f.Reason == JournalVerifier.ReasonUnknownDevice && f.DeviceId == Fixtures.Id(2));
        var gap = Assert.Single(report.Gaps);
        Assert.Equal((Fixtures.Device, 4L, 6L), (gap.DeviceId, gap.AfterSeq, gap.BeforeSeq));
        Assert.Equal(2, report.Devices.Count);
        Assert.Contains(report.Devices, d => d.DeviceId == Fixtures.Id(2) && !d.Known && d.Role == "");
        Assert.Contains(report.Lines(), line => line.StartsWith("gap     device", StringComparison.Ordinal));
        Assert.Contains("FAILED", report.Lines().Last(), StringComparison.Ordinal);

        // The same entries with no device at all: every one is from an unknown device.
        var nobody = JournalVerifier.Verify(entries, []);
        Assert.Equal(2, nobody.UnknownDevices);
        Assert.Equal(0, nobody.Verified);
    }
}
