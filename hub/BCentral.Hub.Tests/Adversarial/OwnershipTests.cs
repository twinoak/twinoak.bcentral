using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "Ownership": what POST /sync/entries takes from whom (sync-protocol.md,
// "The ownership rule" and "The single-writer rule"), attacked from a staff session and from a
// hub-role session.
[Collection(AdversarialCollection.Name)]
public sealed class OwnershipTests
{
    private readonly AdversarialRig rig;

    public OwnershipTests(AdversarialRig rig)
    {
        this.rig = rig;
    }

    private string IncidentA => rig.StaffA.Id(Fixtures.Incident);

    [Fact]
    public async Task A_staff_session_pushing_entries_with_another_device_s_deviceId_is_refused_entry_by_entry()
    {
        var staff = rig.StaffA;
        var admin = rig.AdminA;
        // Relayed: the admin's own valid signature under the admin's id, offered by the staff device.
        var relayed = AdversarialRig.Note(admin.DeviceId!, 500, IncidentA, "relayed from the admin");
        relayed["signature"] = admin.Sign(relayed);
        // Forged: the admin's id, the staff device's key.
        var forged = AdversarialRig.Note(admin.DeviceId!, 501, IncidentA, "forged in the admin's name");
        forged["signature"] = staff.Sign(forged);
        // And one honest note of its own in the same batch, which goes in.
        var own = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "the staff's own");
        own["signature"] = staff.Sign(own);
        var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [relayed, forged, own]));
        var rejected = AdversarialRig.Rejected(result);
        Assert.Equal(RejectReasons.NotYourDevice, rejected[Fields.RequireString(relayed, "id")]);
        Assert.Equal(RejectReasons.BadSignature, rejected[Fields.RequireString(forged, "id")]);
        Assert.Equal(1, result["accepted"]!.GetValue<long>());
        Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(relayed, "id")));
        Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(forged, "id")));
        Assert.NotNull(rig.Hub.Store.Entry(rig.A, Fields.RequireString(own, "id")));
        rig.AssertNoSecretLogged(Fields.String(relayed, "signature"), Fields.String(forged, "signature"));
    }

    [Fact]
    public async Task A_staff_session_pushing_a_mesh_message_in_is_hub_only()
    {
        var staff = rig.StaffA;
        var messageIn = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = staff.DeviceId,
            ["deviceSeq"] = rig.NextSeqA(),
            ["incidentId"] = IncidentA,
            ["timestamp"] = "2026-10-28T19:51:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.MessageIn,
            ["transport"] = Transports.Mesh,
            ["counterpartyId"] = staff.Id(Fixtures.Hans),
            ["text"] = "a radio message nobody received",
            ["dedupeKey"] = new string('a', 64),
        };
        messageIn["signature"] = staff.Sign(messageIn);
        var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [messageIn]));
        Assert.Equal(RejectReasons.HubOnly, AdversarialRig.Rejected(result)[Fields.RequireString(messageIn, "id")]);
        Assert.Null(rig.Hub.Store.EntryByDedupeKey(rig.A, new string('a', 64)));
        // A message_in by phone is the device's own record and goes in.
        var phone = Fields.Clone(messageIn);
        phone["id"] = Ulids.New();
        phone["deviceSeq"] = rig.NextSeqA();
        phone["transport"] = Transports.Phone;
        phone.Remove("dedupeKey");
        phone.Remove("signature");
        phone["signature"] = staff.Sign(phone);
        Assert.Equal(1, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [phone])))["accepted"]!.GetValue<long>());
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_staff_session_pushing_a_mesh_status_change_is_hub_only()
    {
        var staff = rig.StaffA;
        foreach (var status in new[] { Statuses.Sent, Statuses.Delivered, Statuses.GivenUp })
        {
            var change = new JsonObject
            {
                ["id"] = Ulids.New(),
                ["deviceId"] = staff.DeviceId,
                ["deviceSeq"] = rig.NextSeqA(),
                ["incidentId"] = IncidentA,
                ["timestamp"] = "2026-10-28T19:52:00Z",
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Anne",
                ["type"] = EntryTypes.StatusChange,
                ["refersTo"] = staff.Id(Fixtures.W.Order1),
                ["newStatus"] = status,
            };
            change["signature"] = staff.Sign(change);
            var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [change]));
            Assert.Equal(RejectReasons.HubOnly, AdversarialRig.Rejected(result)[Fields.RequireString(change, "id")]);
        }
        // Closing a point is the device's own status change and goes in.
        var close = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = staff.DeviceId,
            ["deviceSeq"] = rig.NextSeqA(),
            ["incidentId"] = IncidentA,
            ["timestamp"] = "2026-10-28T19:53:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.StatusChange,
            ["refersTo"] = staff.Id(Fixtures.W.Courier2Point),
            ["newStatus"] = Statuses.Closed,
            ["text"] = "done",
        };
        close["signature"] = staff.Sign(close);
        Assert.Equal(1, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [close])))["accepted"]!.GetValue<long>());
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_foreign_incidentId_is_unknown_incident()
    {
        var staff = rig.StaffA;
        var ofB = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), rig.IdB(Fixtures.Incident), "into another tenant's incident");
        ofB["signature"] = staff.Sign(ofB);
        var ofNobody = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), Ulids.New(), "into no incident");
        ofNobody["signature"] = staff.Sign(ofNobody);
        var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [ofB, ofNobody]));
        var rejected = AdversarialRig.Rejected(result);
        // The same word for both: nothing says whether the id exists elsewhere.
        Assert.Equal(RejectReasons.UnknownIncident, rejected[Fields.RequireString(ofB, "id")]);
        Assert.Equal(RejectReasons.UnknownIncident, rejected[Fields.RequireString(ofNobody, "id")]);
        Assert.Equal(0, result["accepted"]!.GetValue<long>());
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_deviceSeq_duplicate_is_device_seq_conflict_and_a_gap_is_taken_and_reported()
    {
        var staff = rig.StaffA;
        var seq = rig.NextSeqA();
        var first = AdversarialRig.Note(staff.DeviceId!, seq, IncidentA, "number taken");
        first["signature"] = staff.Sign(first);
        Assert.Equal(1, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [first])))["accepted"]!.GetValue<long>());
        // The same number under another id: a device that forked; the first version stays.
        var duplicate = AdversarialRig.Note(staff.DeviceId!, seq, IncidentA, "the same number again");
        duplicate["signature"] = staff.Sign(duplicate);
        var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [duplicate]));
        Assert.Equal(RejectReasons.DeviceSeqConflict, AdversarialRig.Rejected(result)[Fields.RequireString(duplicate, "id")]);
        Assert.Equal("number taken", Fields.String(rig.Hub.Store.Entry(rig.A, Fields.RequireString(first, "id"))!, "text"));
        Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(duplicate, "id")));
        // The exact same entry again is known, not a conflict.
        Assert.Equal(1, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [first])))["known"]!.GetValue<long>());

        // A gap is not refused (the contract has no such rule: the numbering is "so a reader can
        // see whether anything is missing"); the verifier is where the reader looks.
        for (var i = 0; i < 9; i++)
        {
            rig.NextSeqA();
        }
        var afterGap = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "after a gap of nine");
        afterGap["signature"] = staff.Sign(afterGap);
        Assert.Equal(1, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [afterGap])))["accepted"]!.GetValue<long>());
        var entries = rig.Hub.Store.AllEntries(rig.A).Where(e => Fields.String(e, "deviceId") == staff.DeviceId).ToList();
        var report = JournalVerifier.Verify(entries, rig.Hub.Store.AllDevices(rig.A).Select(d => d.Device)).ToJson(rig.Hub.Clock.Now);
        var gapEnd = Fields.RequireInteger(afterGap, "deviceSeq");
        Assert.Contains(report["gaps"]!.AsArray(), g => Fields.String((JsonObject)g!, "deviceId") == staff.DeviceId && ((JsonObject)g!)["beforeSeq"]!.GetValue<long>() == gapEnd);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_hub_role_session_pushing_for_a_device_of_the_other_association_is_unknown_device()
    {
        var pairing = rig.Hub.Services.GetRequiredService<Invitations>().MintPairing(rig.A, "own").Code;
        var peer = rig.Hub.NewClient();
        await peer.EnrollWithCode(pairing, "own");
        await peer.LoginOrThrow();
        rig.Secret(pairing, peer.Cookie);
        var before = rig.SnapshotOf(rig.B);
        // B's device, B's incident, B's own valid signature — offered by a peer of A.
        var ofB = AdversarialRig.Note(rig.StaffB.DeviceId!, rig.NextSeqB(), rig.IdB(Fixtures.Incident), "B's entry through A's peer");
        ofB["signature"] = rig.StaffB.Sign(ofB);
        // And an entry of A's staff device, which a peer may push.
        var ofA = AdversarialRig.Note(rig.StaffA.DeviceId!, rig.NextSeqA(), IncidentA, "A's entry through A's peer");
        ofA["signature"] = rig.StaffA.Sign(ofA);
        var result = await peer.Push(Fixtures.Envelope(rig.Hub.HubId, [], [], [ofB, ofA]));
        Assert.Equal(RejectReasons.UnknownDevice, AdversarialRig.Rejected(result)[Fields.RequireString(ofB, "id")]);
        Assert.Equal(1, result["accepted"]!.GetValue<long>());
        Assert.Null(rig.Hub.Store.Entry(rig.A, Fields.RequireString(ofB, "id")));
        Assert.Null(rig.Hub.Store.Entry(rig.B, Fields.RequireString(ofB, "id")));
        before.AssertRowsUnchanged(rig.SnapshotOf(rig.B));
        rig.AssertNoSecretLogged();
    }
}
