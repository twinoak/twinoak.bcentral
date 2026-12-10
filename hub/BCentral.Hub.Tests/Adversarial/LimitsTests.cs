using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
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
    public async Task Two_hundred_invitations_in_a_minute_are_three_open_codes_and_197_refusals_and_the_hub_is_healthy()
    {
        // The caps on open codes (sync-protocol.md, P5-02; P4-17 minted all two hundred): three
        // per minting device, ten per association. Six digits against five guesses a code is
        // only as good as the number of codes open at once.
        var voucher = rig.Hub.NewClient();
        await voucher.EnrollWithCode(await rig.AdminA.Invite(), "a generous voucher");
        rig.Secret(voucher.Cookie);
        var codes = new List<string>();
        var refusals = 0;
        for (var i = 0; i < 200; i++)
        {
            var response = await voucher.Post("/auth/invitations");
            if (response.StatusCode == HttpStatusCode.Created)
            {
                var code = Fields.RequireString(await HubClient.Json(response), "code");
                Assert.Matches("^[0-9]{6}$", code);
                Assert.DoesNotContain(code, codes);
                codes.Add(code);
                rig.Secret(code);
                continue;
            }
            Assert.Equal((HttpStatusCode)429, response.StatusCode);
            var error = await HubClient.Json(response);
            Assert.Equal(ErrorCodes.InvitationsPaused, Fields.String(error, "code"));
            // Retry-After is the time until the first of the three expires: within the code's
            // five minutes, and the header says what the body says.
            var retry = int.Parse(Assert.Single(response.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(retry, 1, (int)Limits.InvitationLifetime.TotalSeconds);
            Assert.Equal(retry, (int)Fields.Integer((JsonObject)error["details"]!, "retryAfterSeconds")!);
            refusals++;
        }
        Assert.Equal(Limits.OpenInvitationsPerDevice, codes.Count);
        Assert.Equal(200 - Limits.OpenInvitationsPerDevice, refusals);
        Assert.Equal(Limits.OpenInvitationsPerDevice, rig.Hub.Store.OpenInvitations(rig.A, Roles.Staff, rig.Hub.Clock.Now).Count(i => i.VoucherDeviceId == voucher.DeviceId));
        await AdversarialRig.AssertHealthy(voucher);
        // P5-17 (open-questions 4.7): 197 refusals are one pause, and the audit has one row for
        // it — the device that hit the cap, its role — not 197 and not none.
        int PauseRows()
        {
            return rig.Hub.Store.AuditPage(rig.A, null, 1000).Count(row => Fields.String(row, "event") == AuditEvents.InvitationsPaused && Fields.String(row, "deviceId") == voucher.DeviceId && Fields.String(row, "detail") == AuditEvents.OpenCodesAtTheCap && Fields.String(row, "role") == Roles.Staff);
        }

        Assert.Equal(1, PauseRows());

        // A used code stops counting: the first enrols a newcomer, a second use is gone, and
        // the voucher may mint exactly one more.
        var newcomer = rig.Hub.NewClient();
        await newcomer.EnrollWithCode(codes[0], "one of three");
        rig.Secret(newcomer.Cookie);
        var again = rig.Hub.NewClient();
        Assert.Equal(HttpStatusCode.Gone, (await again.Post("/auth/enroll", new JsonObject { ["code"] = codes[0], ["deviceName"] = "x", ["publicKey"] = again.Jwk })).StatusCode);
        var fourth = await voucher.Invite();
        rig.Secret(fourth);
        Assert.Equal((HttpStatusCode)429, (await voucher.Post("/auth/invitations")).StatusCode);
        // The mint in between ended the first pause; this refusal begins a second one, and a
        // refusal after it belongs to the same.
        Assert.Equal(2, PauseRows());
        Assert.Equal((HttpStatusCode)429, (await voucher.Post("/auth/invitations")).StatusCode);
        Assert.Equal(2, PauseRows());

        // The cap is the device's own: another device of the association still mints, and the
        // other association's open codes are not counted with A's.
        rig.Secret(await newcomer.Invite());
        Assert.DoesNotContain(rig.Hub.Store.OpenInvitations(rig.B, Roles.Staff, rig.Hub.Clock.Now), i => i.VoucherDeviceId == voucher.DeviceId);
        rig.AssertNoSecretLogged();
    }

    [Fact]
    public async Task The_eleventh_open_invitation_of_an_association_is_refused_whoever_asks()
    {
        // An association of its own, so the count is this test's: four devices mint three, three,
        // three and one — ten open codes — and the fifth device's first is refused.
        var association = Ulids.New();
        using var own = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "caps");
        var admin = own.NewClient();
        await admin.EnrollWithAdminPassword();
        var devices = new List<HubClient> { admin };
        for (var i = 0; i < 4; i++)
        {
            var device = own.NewClient();
            await device.EnrollWithCode(await admin.Invite(), "device " + i);
            devices.Add(device);
        }
        var minted = 0;
        foreach (var device in devices.Take(4))
        {
            while (minted < Limits.OpenInvitationsPerAssociation)
            {
                var response = await device.Post("/auth/invitations");
                if (response.StatusCode != HttpStatusCode.Created)
                {
                    Assert.Equal(ErrorCodes.InvitationsPaused, await HubClient.Code(response));
                    break;
                }
                minted++;
            }
        }
        Assert.Equal(Limits.OpenInvitationsPerAssociation, minted);
        Assert.Equal(Limits.OpenInvitationsPerAssociation, own.Store.OpenInvitations(association, Roles.Staff, own.Clock.Now).Count);
        var eleventh = await devices[4].Post("/auth/invitations");
        Assert.Equal((HttpStatusCode)429, eleventh.StatusCode);
        Assert.Equal(ErrorCodes.InvitationsPaused, await HubClient.Code(eleventh));
        Assert.True(eleventh.Headers.Contains("Retry-After"));
        // A pairing code is the CLI's and counts against neither cap.
        own.Services.GetRequiredService<Invitations>().MintPairing(association, "boxc");
        Assert.Equal(Limits.OpenInvitationsPerAssociation, own.Store.OpenInvitations(association, Roles.Staff, own.Clock.Now).Count);

        // The codes expire: five minutes on, nothing counts and minting resumes.
        own.Clock.Offset = Limits.InvitationLifetime + TimeSpan.FromSeconds(1);
        Assert.Empty(own.Store.OpenInvitations(association, Roles.Staff, own.Clock.Now));
        // The sessions are thirty days; the device mints again.
        Assert.Equal(HttpStatusCode.Created, (await devices[4].Post("/auth/invitations")).StatusCode);

        // Ten wrong guesses still kill every open code and pause minting (the P4-03 rule).
        await devices[4].Invite();
        var guesser = own.NewClient();
        var real = own.Store.RecentInvitations(own.Clock.Now).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        var guesses = Enumerable.Range(0, 1000).Select(n => n.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)).Where(code => !real.Contains(code)).Take(Limits.InvitationGuessesBeforePause).ToList();
        for (var i = 0; i < guesses.Count; i++)
        {
            guesser.Ip = "10.99.0." + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await guesser.Post("/auth/enroll", new JsonObject { ["code"] = guesses[i], ["deviceName"] = "guess", ["publicKey"] = guesser.Jwk });
        }
        Assert.Empty(own.Store.OpenInvitations(association, Roles.Staff, own.Clock.Now));
        var paused = await admin.Post("/auth/invitations");
        Assert.Equal((HttpStatusCode)429, paused.StatusCode);
        Assert.Equal(ErrorCodes.InvitationsPaused, await HubClient.Code(paused));
    }

    // P5-17 (open-questions 4.10): the per-device request limit is a number of the contract, and
    // the number the hub enforces is that one. Both contract files say it in the same words.
    [Fact]
    public void The_request_limit_the_contract_names_is_the_one_the_hub_enforces()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), Limits.RateWindow);
        foreach (var file in new[] { "sync-api.openapi.yaml", "sync-protocol.md" })
        {
            var text = File.ReadAllText(Path.Combine(Fixtures.ContractDirectory, file));
            var match = Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "([0-9]+) requests a minute for one device session"));
            Assert.Equal(Limits.RequestsPerDevice, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    // P5-04: Limits.RequestsPerDevice was a number nobody enforced. A device that spreads its
    // requests over many addresses never meets the per-IP limit; the per-device one stops it, with
    // the contract's 429 rate_limited and Retry-After, and stops nobody else.
    [Fact]
    public async Task A_device_over_its_request_rate_is_429_from_any_address_and_nobody_else_is()
    {
        var association = Ulids.New();
        using var own = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "rate");
        var admin = own.NewClient();
        await admin.EnrollWithAdminPassword();
        var greedy = own.NewClient();
        await greedy.EnrollWithCode(await admin.Invite(), "a greedy device");
        var modest = own.NewClient();
        await modest.EnrollWithCode(await admin.Invite(), "a modest device");
        Assert.True(Limits.RequestsPerDevice > Limits.RequestsPerIp, "the per-device limit is the one a device alone on its address never meets");

        // The whole allowance, from sixteen addresses (none of them near the per-IP limit).
        for (var i = 0; i < Limits.RequestsPerDevice; i++)
        {
            greedy.Ip = "10.88.0." + ((i % 16) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var within = await greedy.Get("/sync/summary");
            Assert.True(within.StatusCode == HttpStatusCode.OK, $"request {i + 1} answered {(int)within.StatusCode}");
        }

        // The next one is refused, by name, with the wait — from a known address and a new one.
        foreach (var ip in new[] { "10.88.0.1", "10.88.1.1" })
        {
            greedy.Ip = ip;
            var over = await greedy.Get("/sync/summary");
            Assert.Equal((HttpStatusCode)429, over.StatusCode);
            var error = await HubClient.Json(over);
            Assert.Equal(ErrorCodes.RateLimited, Fields.String(error, "code"));
            var retry = int.Parse(Assert.Single(over.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(retry, 1, (int)Limits.RateWindow.TotalSeconds);
            Assert.Equal(retry, (int)Fields.Integer((JsonObject)error["details"]!, "retryAfterSeconds")!);
        }
        // Every route behind a device session, and before the body is looked at: nothing is stored.
        var incidentId = Ulids.New();
        var note = AdversarialRig.Note(greedy.DeviceId!, 1, incidentId, "over the rate");
        note["signature"] = greedy.Sign(note);
        var push = await greedy.Post("/sync/entries", Fixtures.Envelope(greedy.DeviceId!, [], [], [note]));
        Assert.Equal((HttpStatusCode)429, push.StatusCode);
        Assert.Equal(ErrorCodes.RateLimited, await HubClient.Code(push));
        Assert.Empty(own.Store.AllEntries(association));
        Assert.Equal((HttpStatusCode)429, (await greedy.Get("/events")).StatusCode);
        Assert.Equal((HttpStatusCode)429, (await greedy.Post("/auth/invitations")).StatusCode);

        // Nobody else is refused: the other device, the admin, a stranger at the door — and the
        // greedy device can still ask who it is (GET /auth/me refuses nobody).
        Assert.Equal(HttpStatusCode.OK, (await modest.Get("/sync/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/admin/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await own.NewClient().Get("/auth/challenge")).StatusCode);
        Assert.True((await HubClient.Json(await greedy.Get("/auth/me")))["authenticated"]!.GetValue<bool>());
        await AdversarialRig.AssertHealthy(modest);

        // The window passes and the device is served again.
        own.Clock.Offset += Limits.RateWindow + TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.OK, (await greedy.Get("/sync/summary")).StatusCode);
        AdversarialRig.AssertNoSecretIn(own.Logs, [greedy.Cookie!, admin.Cookie!, HubFixture.AdminPassword]);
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
    public async Task A_label_with_control_characters_is_invalid_schema_and_nothing_is_stored()
    {
        // journal.schema.json's singleLine and multiLine patterns (P5-02; P4-17 found the label
        // stored as typed): no control character in a text field, tab and the line ends in the
        // two multi-line ones only.
        var staff = rig.StaffA;
        JsonObject RegisterEntry(string field, string value)
        {
            var entry = new JsonObject
            {
                ["id"] = Ulids.New(),
                ["label"] = "Hans",
                ["createdAt"] = "2026-12-06T10:00:00Z",
                ["createdOnDevice"] = staff.DeviceId,
                ["updatedAt"] = "2026-12-06T10:00:00Z",
            };
            entry[field] = value;
            return entry;
        }

        var refused = new List<(JsonObject Entry, string Pointer)>
        {
            (RegisterEntry("label", "Hans\u0007\u001b[31m\u0000"), "/label"),
            (RegisterEntry("label", "Hans\u007f"), "/label"),
            // A single-line field takes no line end either — not in the middle, not as its last
            // character (the pattern's end is the end of the string, not of a line).
            (RegisterEntry("label", "Hans\nJensen"), "/label"),
            (RegisterEntry("label", "Hans\n"), "/label"),
            (RegisterEntry("label", "Hans\tJensen"), "/label"),
            (RegisterEntry("person", "Hans\u0001Jensen"), "/person"),
            (RegisterEntry("phone", "+45 12\u001b34"), "/phone"),
            (RegisterEntry("street", "Strandvejen\r\n4"), "/street"),
            (RegisterEntry("role", "pumpe\u0000hold"), "/role"),
            (RegisterEntry("notes", "nøgle hos naboen\u0008"), "/notes"),
            (RegisterEntry("notes", "bell\u0007"), "/notes"),
        };
        foreach (var (entry, pointer) in refused)
        {
            var result = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [entry], []));
            Assert.Equal(0, result["accepted"]!.GetValue<long>());
            var rejected = (JsonObject)Assert.Single(result["rejected"]!.AsArray())!;
            Assert.Equal(RejectKinds.Register, Fields.String(rejected, "kind"));
            Assert.Equal(RejectReasons.InvalidSchema, Fields.String(rejected, "reason"));
            Assert.Equal(pointer, Fields.String(rejected, "pointer"));
            Assert.Null(rig.Hub.Store.RegisterEntry(rig.A, Fields.RequireString(entry, "id")));
        }

        // Notes are multi-line: tab, line feed and carriage return are text, and so is every
        // printable character of any script.
        var notes = RegisterEntry("notes", "nøgle hos naboen\r\n\tring først — 做得好");
        var taken = await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [notes], []));
        Assert.Equal(1, taken["accepted"]!.GetValue<long>());
        Assert.Equal("nøgle hos naboen\r\n\tring først — 做得好", Fields.String(rig.Hub.Store.RegisterEntry(rig.A, Fields.RequireString(notes, "id"))!, "notes"));

        // An entry's operator and text follow the same two rules.
        var seq = rig.NextSeqA();
        var bell = AdversarialRig.Note(staff.DeviceId!, seq, IncidentA, "vand i kælderen\u0007");
        bell["signature"] = staff.Sign(bell);
        var bellResult = (JsonObject)Assert.Single((await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [bell])))["rejected"]!.AsArray())!;
        Assert.Equal(RejectReasons.InvalidSchema, Fields.String(bellResult, "reason"));
        Assert.Equal("/text", Fields.String(bellResult, "pointer"));
        var named = AdversarialRig.Note(staff.DeviceId!, seq, IncidentA, "vand i kælderen");
        named["operator"] = "Anne\nhub";
        named["signature"] = staff.Sign(named);
        var namedResult = (JsonObject)Assert.Single((await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [named])))["rejected"]!.AsArray())!;
        Assert.Equal("/operator", Fields.String(namedResult, "pointer"));
        var lines = AdversarialRig.Note(staff.DeviceId!, seq, IncidentA, "vand i kælderen\n\tpumpe bestilt");
        lines["signature"] = staff.Sign(lines);
        Assert.Equal(1, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [lines])))["accepted"]!.GetValue<long>());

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
            // A bad id is not echoed back as the rejection's id: the list and the place are
            // (P5-28), so the client can tell which of its objects it was.
            Assert.Equal("", Fields.String(rejected, "id"));
            Assert.Equal("entries", Fields.String(rejected, "list"));
            Assert.Equal(0, (int)rejected["index"]!);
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
