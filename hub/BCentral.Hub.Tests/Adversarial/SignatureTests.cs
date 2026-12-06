using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Tests.Http;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "Signatures" (P4-16): an entry's signature attacked on ingest and in an
// export.
[Collection(AdversarialCollection.Name)]
public sealed class SignatureTests
{
    private readonly AdversarialRig rig;

    public SignatureTests(AdversarialRig rig)
    {
        this.rig = rig;
    }

    private string IncidentA => rig.StaffA.Id(Fixtures.Incident);

    [Fact]
    public async Task A_valid_entry_re_signed_by_another_enrolled_device_is_bad_signature()
    {
        var staff = rig.StaffA;
        var entry = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "signed by the wrong device");
        // The admin is enrolled and its key is good — for the admin's entries.
        entry["signature"] = rig.AdminA.Sign(entry);
        var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [entry]));
        Assert.Equal(RejectReasons.BadSignature, AdversarialRig.Rejected(result)[Fields.RequireString(entry, "id")]);
        // Signed by B's device, enrolled in another association: the same answer.
        entry["signature"] = rig.StaffB.Sign(entry);
        result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [entry]));
        Assert.Equal(RejectReasons.BadSignature, AdversarialRig.Rejected(result)[Fields.RequireString(entry, "id")]);
        // Signed by the hub's own key, the one every peer trusts for the hub's entries: not this device's.
        using var hubKey = DeviceKeys.FromPkcs8(rig.Hub.Store.HubKey().Pkcs8PrivateKey);
        entry["signature"] = Signing.SignEntry(hubKey, entry);
        result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [entry]));
        Assert.Equal(RejectReasons.BadSignature, AdversarialRig.Rejected(result)[Fields.RequireString(entry, "id")]);
        Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(entry, "id")));
        rig.AssertNoSecretLogged(Fields.String(entry, "signature"));
    }

    [Fact]
    public async Task A_field_modified_after_signing_is_bad_signature()
    {
        var staff = rig.StaffA;
        foreach (var (field, value) in new (string, JsonNode)[]
        {
            ("text", "the text changed after signing"),
            ("timestamp", "2026-10-28T23:59:59Z"),
            ("operator", "somebody else"),
            ("clockTrust", ClockTrusts.Ntp),
            ("incidentId", IncidentA),
            ("deviceSeq", 999_999),
            ("id", Ulids.New()),
        })
        {
            var entry = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "as signed");
            if (field == "incidentId")
            {
                // Signed over another incident's id, then pointed at this one.
                entry["incidentId"] = Ulids.New();
            }
            entry["signature"] = staff.Sign(entry);
            entry[field] = value;
            var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [entry]));
            var rejected = AdversarialRig.Rejected(result);
            Assert.Equal(RejectReasons.BadSignature, rejected[Fields.RequireString(entry, "id")]);
            Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(entry, "id")));
        }
        // A field added after signing (a tag) is a change too.
        var tagged = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "tagged after signing");
        tagged["signature"] = staff.Sign(tagged);
        tagged["pointIds"] = new JsonArray(staff.Id(Fixtures.W.Courier2Point));
        var taggedResult = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [tagged]));
        Assert.Equal(RejectReasons.BadSignature, AdversarialRig.Rejected(taggedResult)[Fields.RequireString(tagged, "id")]);
        // One signature moved onto another entry.
        var one = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "one");
        var two = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "two");
        two["signature"] = staff.Sign(one);
        var moved = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [two]));
        Assert.Equal(RejectReasons.BadSignature, AdversarialRig.Rejected(moved)[Fields.RequireString(two, "id")]);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task An_unsigned_entry_with_requireSignatures_on_is_signature_required()
    {
        Assert.True(rig.Hub.Store.Association(rig.A)!.RequireSignatures);
        var staff = rig.StaffA;
        var unsigned = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "never signed");
        // Posted as it is (HubClient.Push would sign the device's own unsigned entries, as the app does).
        var response = await staff.Post("/sync/entries", Fixtures.Envelope(staff.DeviceId!, [], [], [unsigned]));
        await AdversarialRig.AssertStatus(HttpStatusCode.OK, response);
        var result = await HubClient.Json(response);
        AdversarialRig.AssertRejected(result, Fields.RequireString(unsigned, "id"), RejectReasons.SignatureRequired);
        Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(unsigned, "id")));
        // An empty or malformed signature is not an unsigned entry: the schema refuses it first.
        foreach (var bad in new[] { "", "not-a-signature", new string('A', 85), new string('A', 87) })
        {
            var malformed = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "malformed signature");
            malformed["signature"] = bad;
            var malformedResult = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [malformed]));
            AdversarialRig.AssertRejected(malformedResult, Fields.RequireString(malformed, "id"), RejectReasons.InvalidSchema);
        }
        // 86 valid base64url characters that are not a signature: bad_signature.
        var random = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "random bytes as a signature");
        random["signature"] = Base64Url.Random(64);
        Assert.Equal(86, Fields.RequireString(random, "signature").Length);
        var randomResult = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [random]));
        AdversarialRig.AssertRejected(randomResult, Fields.RequireString(random, "id"), RejectReasons.BadSignature);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_hub_signed_message_in_claimed_by_a_non_hub_device_is_refused()
    {
        var staff = rig.StaffA;
        // The hub writes a radio fact, signed with its own key.
        var hubEntry = rig.Hub.Store.AppendHubEntry(rig.A, new JsonObject
        {
            ["incidentId"] = IncidentA,
            ["timestamp"] = Timestamps.Wire(rig.Hub.Clock.Now),
            ["clockTrust"] = ClockTrusts.Unknown,
            ["operator"] = "hub",
            ["type"] = EntryTypes.MessageIn,
            ["transport"] = Transports.Mesh,
            ["counterpartyId"] = staff.Id(Fixtures.Hans),
            ["text"] = "heard on the radio",
            ["dedupeKey"] = new string('b', 64),
        });
        Assert.NotNull(Fields.String(hubEntry, "signature"));
        // The staff device claims it as its own, with the hub's signature kept: the signature does
        // not cover this deviceId.
        var claimed = Fields.Clone(hubEntry);
        claimed["id"] = Ulids.New();
        claimed["deviceId"] = staff.DeviceId;
        claimed["deviceSeq"] = rig.NextSeqA();
        claimed["dedupeKey"] = new string('c', 64);
        var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [claimed]));
        Assert.Equal(RejectReasons.BadSignature, AdversarialRig.Rejected(result)[Fields.RequireString(claimed, "id")]);
        // Re-signed with the staff device's own key, it is a radio fact from a device that is not
        // a hub: hub_only.
        claimed["signature"] = staff.Sign(claimed);
        result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [claimed]));
        Assert.Equal(RejectReasons.HubOnly, AdversarialRig.Rejected(result)[Fields.RequireString(claimed, "id")]);
        Assert.Null(rig.Hub.Store.EntryByDedupeKey(rig.A, new string('c', 64)));
        // The hub's own entry stands, verifying against the key it publishes.
        var identity = await HubClient.Json(await rig.Hub.NewClient().Get("/.well-known/bcentral-hub.json"));
        using var hubKey = DeviceKeys.FromJwk((JsonObject)identity["publicKey"]!)!;
        Assert.True(Signing.VerifyEntry(hubEntry, [hubKey]));
        rig.AssertNoSecretLogged(Fields.String(hubEntry, "signature"));
    }

    [Fact]
    public async Task Verify_on_a_tampered_export_exits_non_zero()
    {
        var staff = rig.StaffA;
        var devices = (await HubClient.Json(await staff.Get("/sync/devices")))["devices"]!.AsArray().Select(d => (JsonObject)d!).ToList();
        var export = staff.OwnWalkthrough();
        export["devices"] = new JsonArray(devices.Select(d => (JsonNode)new JsonObject
        {
            ["deviceId"] = Fields.RequireString(d, "deviceId"),
            ["name"] = Fields.RequireString(d, "name"),
            ["role"] = Fields.RequireString(d, "role"),
            ["publicKey"] = d["publicKey"]!.DeepClone(),
            ["revoked"] = Devices.IsRevoked(d),
        }).ToArray());
        var directory = Path.Combine(Path.GetTempPath(), "bcentral-adversarial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "export.json");
            var intact = Fields.Serialize(export);
            File.WriteAllText(file, intact);
            Assert.Equal(0, Cli.Run(["verify", file, "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader("")));

            // One byte of a text.
            File.WriteAllText(file, intact.Replace("Ringede til forsyningen", "Ringede til forsyningem", StringComparison.Ordinal));
            var stdout = new StringWriter();
            Assert.Equal(1, Cli.Run(["verify", file, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader("")));
            Assert.Contains(RejectReasons.BadSignature, stdout.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("forsyningem", stdout.ToString(), StringComparison.Ordinal);

            // A signature removed from one entry.
            var stripped = Fields.ParseObject(intact);
            ((JsonObject)stripped["entries"]![5]!).Remove("signature");
            File.WriteAllText(file, Fields.Serialize(stripped));
            stdout = new StringWriter();
            Assert.Equal(1, Cli.Run(["verify", file, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader("")));
            Assert.Contains("unsigned", stdout.ToString(), StringComparison.Ordinal);

            // A device's key swapped for another's in the file: everything of that device fails.
            var swapped = Fields.ParseObject(intact);
            var mine = swapped["devices"]!.AsArray().Select(d => (JsonObject)d!).First(d => Fields.String(d, "deviceId") == staff.DeviceId);
            mine["publicKey"] = rig.AdminA.Jwk;
            File.WriteAllText(file, Fields.Serialize(swapped));
            stdout = new StringWriter();
            Assert.Equal(1, Cli.Run(["verify", file, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader("")));
            Assert.Contains("13 bad signature(s)", stdout.ToString(), StringComparison.Ordinal);

            // An entry added to the file in the device's name.
            var added = Fields.ParseObject(intact);
            var extra = AdversarialRig.Note(staff.DeviceId!, 14, staff.Id(Fixtures.Incident), "added to the export");
            extra["signature"] = rig.AdminA.Sign(extra);
            added["entries"]!.AsArray().Add(extra);
            File.WriteAllText(file, Fields.Serialize(added));
            Assert.Equal(1, Cli.Run(["verify", file, "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader("")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
        rig.AssertNoSecretLogged();
    }
}
