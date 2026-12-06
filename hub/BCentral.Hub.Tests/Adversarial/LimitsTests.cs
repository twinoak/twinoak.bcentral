using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Events;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "Limits and robustness": oversized, too deep, too many, too long, badly
// shaped — each answered with the contract's error, the hub healthy afterwards, and nothing of the
// request body in the log at Information or above.
[Collection(AdversarialCollection.Name)]
public sealed class LimitsTests
{
    private readonly AdversarialRig rig;

    public LimitsTests(AdversarialRig rig)
    {
        this.rig = rig;
    }

    private string IncidentA => rig.StaffA.Id(Fixtures.Incident);

    // The hub's log at Information and above (the fixture captures every level; hosting's own
    // Debug and Trace lines are not what a deployment writes).
    private IEnumerable<string> InformationLog => rig.Hub.Logs.Lines.Where(line => !line.StartsWith("Trace ", StringComparison.Ordinal) && !line.StartsWith("Debug ", StringComparison.Ordinal));

    private void AssertNotLogged(string marker)
    {
        Assert.DoesNotContain(InformationLog, line => line.Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_2_MiB_body_is_413_and_the_hub_is_healthy()
    {
        const string marker = "P4-17-MARKER-TWO-MIB";
        var staff = rig.StaffA;
        var body = new JsonObject { ["format"] = "bcentral-journal", ["pad"] = new string('x', 2 * 1024 * 1024) + marker };
        var entries = await staff.Post("/sync/entries", body);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, entries.StatusCode);
        Assert.Equal(ErrorCodes.BodyTooLarge, await HubClient.Code(entries));
        Assert.Equal(Limits.EntriesBodyBytes, (int)Fields.Integer((JsonObject)(await HubClient.Json(entries))["details"]!, "max")!);
        // Without a Content-Length too (chunked), and on a 16 KiB route.
        var chunked = await staff.Send(HttpMethod.Post, "/sync/entries", null, request =>
        {
            request.Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(Fields.Serialize(body))));
            request.Content.Headers.ContentType = HubClient.JsonMedia;
            request.Headers.TransferEncodingChunked = true;
        });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, chunked.StatusCode);
        var elsewhere = await staff.Post("/auth/invitations", new JsonObject { ["pad"] = new string('y', 17 * 1024) + marker });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, elsewhere.StatusCode);
        await AdversarialRig.AssertHealthy(staff);
        Assert.Equal(HttpStatusCode.OK, (await staff.Get("/sync/summary")).StatusCode);
        AssertNotLogged(marker);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_100_deep_JSON_is_400_invalid_body_and_the_hub_is_healthy()
    {
        const string marker = "P4-17-MARKER-DEEP";
        var staff = rig.StaffA;
        var arrays = string.Concat(Enumerable.Repeat("[", 100)) + string.Concat(Enumerable.Repeat("]", 100));
        var objects = string.Concat(Enumerable.Repeat("{\"a\":", 100)) + $"\"{marker}\"" + string.Concat(Enumerable.Repeat("}", 100));
        // Routes that read their body before anything else (the radio routes answer 503 first
        // on a hub without a radio, and the admin routes the role).
        foreach (var (path, text) in new[] { ("/sync/entries", arrays), ("/sync/entries", objects), ("/auth/login", objects), ("/auth/enroll", objects) })
        {
            var response = await staff.Send(HttpMethod.Post, path, null, request =>
            {
                request.Content = new StringContent(text, Encoding.UTF8, "application/json");
            });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ErrorCodes.InvalidBody, await HubClient.Code(response));
        }
        await AdversarialRig.AssertHealthy(staff);
        AssertNotLogged(marker);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task Ten_thousand_entries_in_one_envelope_are_413_and_nothing_is_stored()
    {
        const string marker = "P4-17-MARKER-TEN-THOUSAND";
        var staff = rig.StaffA;
        var before = rig.Hub.Store.AllEntries(rig.A).Count;
        var entries = new JsonArray();
        for (var i = 0; i < 10_000; i++)
        {
            var note = AdversarialRig.Note(staff.DeviceId!, 1_000_000 + i, IncidentA, marker);
            note["signature"] = new string('A', 86);
            entries.Add(note);
        }
        var envelope = Fixtures.Envelope(staff.DeviceId!, [], [], []);
        envelope["entries"] = entries;
        var text = Fields.Serialize(envelope);
        Assert.True(text.Length > Limits.EntriesBodyBytes, "ten thousand entries do not fit in 1 MiB");
        var response = await staff.Post("/sync/entries", envelope);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(ErrorCodes.BodyTooLarge, await HubClient.Code(response));
        Assert.Equal(before, rig.Hub.Store.AllEntries(rig.A).Count);
        // The largest batch that fits is judged entry by entry, as the contract says: 1000 entries
        // (the peer's batch size) with a bad signature each are 1000 rejections, not a 400.
        var batch = Fixtures.Envelope(staff.DeviceId!, [], [], []);
        var thousand = new JsonArray();
        for (var i = 0; i < Limits.PeerBatch; i++)
        {
            var note = AdversarialRig.Note(staff.DeviceId!, 2_000_000 + i, IncidentA, marker);
            note["signature"] = new string('A', 86);
            thousand.Add(note);
        }
        batch["entries"] = thousand;
        var judged = await HubClient.Json(await staff.Post("/sync/entries", batch));
        Assert.Equal(Limits.PeerBatch, judged["rejected"]!.AsArray().Count);
        Assert.All(judged["rejected"]!.AsArray(), r => Assert.Equal(RejectReasons.BadSignature, Fields.String((JsonObject)r!, "reason")));
        Assert.Equal(before, rig.Hub.Store.AllEntries(rig.A).Count);
        await AdversarialRig.AssertHealthy(staff);
        AssertNotLogged(marker);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_fourth_SSE_connection_per_device_closes_the_oldest_and_the_hub_is_healthy()
    {
        var device = rig.Hub.NewClient();
        await device.EnrollWithCode(await rig.AdminA.Invite(), "many streams");
        rig.Secret(device.Cookie);
        var bus = rig.Hub.Services.GetRequiredService<EventBus>();
        await using var first = await SseReader.Open(device);
        await using var second = await SseReader.Open(device);
        await using var third = await SseReader.Open(device);
        await using var fourth = await SseReader.Open(device);
        await using var fifth = await SseReader.Open(device);
        Assert.Equal(Limits.StreamsPerDevice, bus.OpenStreams(rig.A, device.DeviceId!));
        Assert.Null(await first.Next(TimeSpan.FromSeconds(5)));
        Assert.Null(await second.Next(TimeSpan.FromSeconds(5)));
        // The other devices' streams are not touched by one device's excess.
        Assert.Equal(0, bus.OpenStreams(rig.A, rig.StaffB.DeviceId!));
        await AdversarialRig.AssertHealthy(device);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task Two_hundred_invitations_in_a_minute_are_minted_and_the_hub_is_healthy()
    {
        // The contract has no cap on open codes (docs/threat-model.md names the gap): each is
        // single use, five minutes, five guesses; the per-address request rate is the only brake.
        var voucher = rig.Hub.NewClient();
        await voucher.EnrollWithCode(await rig.AdminA.Invite(), "a generous voucher");
        rig.Secret(voucher.Cookie);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 200; i++)
        {
            var response = await voucher.Post("/auth/invitations");
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var code = Fields.RequireString(await HubClient.Json(response), "code");
            Assert.Matches("^[0-9]{6}$", code);
            Assert.True(codes.Add(code), "two open codes are never equal");
            rig.Secret(code);
        }
        Assert.Equal(200, codes.Count);
        await AdversarialRig.AssertHealthy(voucher);
        // Every one is a real, single-use code: the first enrols, the second use is gone.
        var newcomer = rig.Hub.NewClient();
        await newcomer.EnrollWithCode(codes.First(), "one of two hundred");
        rig.Secret(newcomer.Cookie);
        var again = rig.Hub.NewClient();
        Assert.Equal(HttpStatusCode.Gone, (await again.Post("/auth/enroll", new JsonObject { ["code"] = codes.First(), ["deviceName"] = "x", ["publicKey"] = again.Jwk })).StatusCode);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_10000_character_text_is_text_too_long_on_the_radio_and_only_the_body_limit_elsewhere()
    {
        const string marker = "P4-17-MARKER-LONG-TEXT";
        await using var radio = await RadioRig.StartAsync();
        // 10 000 ASCII characters fit the 16 KiB body: the hub counts the bytes and refuses.
        var text = marker + new string('a', 10_000);
        var send = await radio.Send(radio.Hans, text);
        await AdversarialRig.AssertStatus(HttpStatusCode.BadRequest, send);
        var error = await HubClient.Json(send);
        Assert.Equal("text_too_long", Fields.String(error, "code"));
        Assert.Equal(160, (int)Fields.Integer((JsonObject)error["details"]!, "max")!);
        Assert.True(Fields.Integer((JsonObject)error["details"]!, "bytes") > 10_000);
        var sendAll = await radio.Admin.Post("/radio/send-all", new JsonObject { ["incidentId"] = radio.IncidentId, ["counterpartyIds"] = new JsonArray(radio.Hans, radio.Peter), ["text"] = text, ["operator"] = "T" });
        await AdversarialRig.AssertStatus(HttpStatusCode.BadRequest, sendAll);
        Assert.Equal("text_too_long", await HubClient.Code(sendAll));
        // 10 000 Danish letters are 20 000 bytes: over the route's 16 KiB body limit, 413 first.
        var wide = await radio.Send(radio.Hans, marker + new string('å', 10_000));
        await AdversarialRig.AssertStatus(HttpStatusCode.RequestEntityTooLarge, wide);
        Assert.Equal(ErrorCodes.BodyTooLarge, await HubClient.Code(wide));
        Assert.Empty(radio.Script.Sends);
        Assert.DoesNotContain(radio.Hub.Store.AllEntries(radio.Tenant), e => Fields.String(e, "type") == EntryTypes.MessageOut);
        await AdversarialRig.AssertHealthy(radio.Admin);
        // A note of 10 000 characters is a record of the device's own and has no rule but the
        // body limit (the schema gives `text` no length): it is taken.
        var note = AdversarialRig.Note(radio.Admin.DeviceId!, 1, radio.IncidentId, text);
        note["signature"] = radio.Admin.Sign(note);
        var pushed = await radio.Admin.Push(Fixtures.Envelope(radio.Admin.DeviceId!, [], [], [note]));
        Assert.Equal(1, pushed["accepted"]!.GetValue<long>());
        Assert.DoesNotContain(radio.Hub.Logs.Lines.Where(line => !line.StartsWith("Trace ", StringComparison.Ordinal) && !line.StartsWith("Debug ", StringComparison.Ordinal)), line => line.Contains(marker, StringComparison.Ordinal));
        AdversarialRig.AssertNoSecretIn(radio.Hub.Logs, [radio.Admin.Cookie!, HubFixture.AdminPassword]);
    }

    [Fact]
    public async Task A_label_with_control_characters_is_taken_by_the_schema_as_it_stands()
    {
        // The register's `label` has no pattern in journal.schema.json: a label with control
        // characters is stored as typed (docs/threat-model.md names the gap and the proposal).
        var staff = rig.StaffA;
        var label = "Hans\u0007\u001b[31m\u0000";
        var entry = new JsonObject
        {
            ["id"] = Ulids.New(),
            ["label"] = label,
            ["createdAt"] = "2026-12-06T10:00:00Z",
            ["createdOnDevice"] = staff.DeviceId,
            ["updatedAt"] = "2026-12-06T10:00:00Z",
        };
        var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [entry], []));
        Assert.Equal(1, result["accepted"]!.GetValue<long>());
        Assert.Equal(label, Fields.String(rig.Hub.Store.RegisterEntry(rig.A, Fields.RequireString(entry, "id"))!, "label"));
        // It comes back exactly as stored, JSON-escaped on the wire, and the hub stays healthy.
        var page = await HubClient.Json(await staff.Get("/sync/register?since=2026-12-06T09:00:00Z"));
        Assert.Contains(page["register"]!.AsArray(), r => Fields.String((JsonObject)r!, "label") == label);
        await AdversarialRig.AssertHealthy(staff);
        AssertNotLogged("\u001b[31m");
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task A_ULID_of_the_wrong_length_is_the_contract_s_400_or_404_everywhere()
    {
        var staff = rig.StaffA;
        foreach (var bad in new[] { "01JB", new string('0', 25), new string('0', 27), "01JB8ZK3QX9V2M4N6P8R0T2W4I", "01jb8zk3qx9v2m4n6p8r0t2w4y", "../../etc/passwd" })
        {
            var since = await staff.Get($"/sync/since?device={Uri.EscapeDataString(bad)}&seq=0");
            Assert.Equal(HttpStatusCode.BadRequest, since.StatusCode);
            var error = await HubClient.Json(since);
            Assert.Equal(ErrorCodes.InvalidBody, Fields.String(error, "code"));
            Assert.Equal("/device", Fields.String((JsonObject)error["details"]!, "pointer"));
            Assert.Equal(HttpStatusCode.NotFound, (await rig.AdminA.Delete("/admin/devices/" + Uri.EscapeDataString(bad))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await rig.AdminA.Delete("/peers/" + Uri.EscapeDataString(bad))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await rig.AdminA.Get("/admin/audit?before=" + Uri.EscapeDataString(bad))).StatusCode);
            // In an entry: invalid_schema with the pointer, the rest of the batch judged on its own.
            var entry = AdversarialRig.Note(staff.DeviceId!, rig.NextSeqA(), IncidentA, "short id");
            entry["id"] = bad;
            entry["signature"] = staff.Sign(entry);
            var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [entry]));
            var rejected = (JsonObject)Assert.Single(result["rejected"]!.AsArray())!;
            Assert.Equal(RejectReasons.InvalidSchema, Fields.String(rejected, "reason"));
            Assert.Equal("/id", Fields.String(rejected, "pointer"));
            // A bad id is not echoed back as the rejection's id.
            Assert.Equal("", Fields.String(rejected, "id"));
            // And as the envelope's own deviceId: the whole frame is 400.
            var frame = Fixtures.Envelope(bad, [], [], []);
            var frameResponse = await staff.Post("/sync/entries", frame);
            Assert.Equal(HttpStatusCode.BadRequest, frameResponse.StatusCode);
            Assert.Equal("/deviceId", Fields.String((JsonObject)(await HubClient.Json(frameResponse))["details"]!, "pointer"));
        }
        await AdversarialRig.AssertHealthy(staff);
        rig.AssertNoSecretLogged();
    }
}
