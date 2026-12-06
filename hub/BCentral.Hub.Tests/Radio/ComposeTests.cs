using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// The pure rules of P4-05: the text as it goes on the air (text-protocol.md v2), the dedupe key,
// the contact policy's order, the receipt window and the settings from the environment.
public sealed class ComposeTests
{
    [Fact]
    public void The_text_goes_out_as_typed_with_the_drill_prefix_in_a_drill_only()
    {
        Assert.Equal("Meld status", Compose.Text("  Meld status \n", drill: false));
        Assert.Equal("ØVELSE Meld status", Compose.Text("Meld status", drill: true));
        // Seven characters, eight bytes: Ø is two (text-protocol.md says seven; see the report).
        Assert.Equal(8, Compose.ByteLength(Compose.DrillPrefix));
        Assert.Equal(6, Compose.ByteLength("æøå"));
    }

    [Fact]
    public void Exactly_160_bytes_pass_and_161_are_refused_with_the_count()
    {
        var ok = new string('x', 160);
        Assert.Equal(ok, Compose.Text(ok, drill: false));
        var refused = Assert.Throws<RadioRefusedException>(() => Compose.Text(new string('x', 161), drill: false));
        Assert.Equal(400, refused.Status);
        Assert.Equal(RadioErrorCodes.TextTooLong, refused.Code);
        Assert.Equal(161, refused.Details!["bytes"]!.GetValue<int>());
        Assert.Equal(160, refused.Details["max"]!.GetValue<int>());

        // The prefix counts: 152 x fit a drill, 153 do not; Danish letters cost two bytes each.
        Assert.Equal(160, Compose.ByteLength(Compose.Text(new string('x', 152), drill: true)));
        Assert.Equal(161, Assert.Throws<RadioRefusedException>(() => Compose.Text(new string('x', 153), drill: true)).Details!["bytes"]!.GetValue<int>());
        Assert.Equal(160, Compose.ByteLength(Compose.Text(new string('ø', 80), drill: false)));
        Assert.Equal(162, Assert.Throws<RadioRefusedException>(() => Compose.Text(new string('ø', 81), drill: false)).Details!["bytes"]!.GetValue<int>());
    }

    [Fact]
    public void An_empty_text_is_refused_at_the_text_field()
    {
        var refused = Assert.Throws<RadioRefusedException>(() => Compose.Text("   ", drill: false));
        Assert.Equal(RadioErrorCodes.InvalidBody, refused.Code);
        Assert.Equal("/text", Fields.String(refused.Details!, "pointer"));
    }

    [Fact]
    public void The_dedupe_key_is_the_contract_s_hash_and_matches_the_walkthrough()
    {
        var incoming = Fixtures.WalkthroughEntry(Fixtures.W.FreeTextIn);
        var hans = (JsonObject)Fixtures.Walkthrough()["register"]![0]!;
        var timestamp = (uint)Timestamps.Parse(Fields.RequireString(incoming, "timestamp")).ToUnixTimeSeconds();
        var key = Compose.DedupeKey(Fields.RequireString(hans, "publicKey"), timestamp, Fields.RequireString(incoming, "text"));
        Assert.Matches("^[0-9a-f]{64}$", key);
        Assert.Equal(Fields.String(incoming, "dedupeKey"), key);
        // Nothing is normalised: a trailing space is another message.
        Assert.NotEqual(key, Compose.DedupeKey(Fields.RequireString(hans, "publicKey"), timestamp, Fields.RequireString(incoming, "text") + " "));
    }

    [Fact]
    public void The_drafts_validate_against_the_schema_once_the_store_stamps_them()
    {
        var at = DateTimeOffset.Parse("2026-12-05T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var message = Compose.MessageOut(Fixtures.Incident, at, ClockTrusts.Unknown, "Thomas", Fixtures.Hans, "Meld status", null, null, null);
        Assert.Null(message["batchId"]);
        Assert.Null(message["pointIds"]);
        Stamp(message);
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.JournalEntry, message));

        var batch = Compose.MessageOut(Fixtures.Incident, at, ClockTrusts.Unknown, "Thomas", Fixtures.Hans, "Meld status", Ulids.New(), Fixtures.W.FreeTextIn, [Fixtures.W.Courier2Point]);
        Stamp(batch);
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.JournalEntry, batch));

        var status = Compose.StatusChange(Entry.From(message), at, ClockTrusts.Unknown, "hub", Statuses.Sent, null);
        Stamp(status);
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.JournalEntry, status));
        Assert.Null(status["text"]);

        var incoming = Compose.MessageIn(Fixtures.Incident, at, ClockTrusts.Unknown, Fixtures.Hans, "R1", Compose.DedupeKey(HansKey, Epoch, "R1"), null);
        Stamp(incoming);
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.JournalEntry, incoming));
        Assert.Equal(Compose.HubOperator, Fields.String(incoming, "operator"));
        Assert.Null(incoming["pointIds"]);
        // Tagged (P4-14): the sender's assignments as pointIds; an empty list is absent.
        var tagged = Compose.MessageIn(Fixtures.Incident, at, ClockTrusts.Unknown, Fixtures.Hans, "R1", Compose.DedupeKey(HansKey, Epoch, "R1"), [Fixtures.W.Courier2Point]);
        Stamp(tagged);
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.JournalEntry, tagged));
        Assert.Equal([Fixtures.W.Courier2Point], Entry.From(tagged).PointIds);
        Assert.Null(Compose.MessageIn(Fixtures.Incident, at, ClockTrusts.Unknown, Fixtures.Hans, "R1", Compose.DedupeKey(HansKey, Epoch, "R1"), [])["pointIds"]);

        var unknown = Compose.UnknownRegisterEntry(PeterKey, PeterKey[..12], at, Fixtures.Device);
        Assert.Null(Fixtures.Validator.Check(Core.Validation.SchemaShape.RegisterEntry, unknown));
        Assert.Equal("unknown b1b1b1b1b1b1", Fields.String(unknown, "label"));
        Assert.Equal("private", Fields.String(unknown, "origin"));
    }

    private static void Stamp(JsonObject draft)
    {
        draft["id"] = Ulids.New();
        draft["deviceId"] = Fixtures.Device;
        draft["deviceSeq"] = 1;
    }

    [Fact]
    public void Assigned_first_puts_open_point_assignments_then_the_recently_heard_then_the_rest()
    {
        var incident = Fixtures.Incident;
        string[] radios = [Fixtures.Id(1), Fixtures.Id(2), Fixtures.Id(3), Fixtures.Id(4), Fixtures.Id(5)];
        var keyed = radios.Select((id, i) => new JsonObject { ["id"] = id, ["publicKey"] = string.Concat(Enumerable.Repeat((0x20 + i).ToString("x2", System.Globalization.CultureInfo.InvariantCulture), 32)), ["label"] = $"R{i}" }).ToList();
        var seq = 0;
        JsonObject Make(string type, string timestamp, Action<JsonObject> fill)
        {
            var entry = new JsonObject
            {
                ["id"] = Fixtures.Id(100 + seq),
                ["incidentId"] = incident,
                ["deviceId"] = Fixtures.Device,
                ["deviceSeq"] = ++seq,
                ["timestamp"] = timestamp,
                ["clockTrust"] = ClockTrusts.Manual,
                ["operator"] = "Thomas",
                ["type"] = type,
            };
            fill(entry);
            return entry;
        }
        var note = Make(EntryTypes.Note, "2026-12-05T10:00:00Z", e => e["text"] = "origin");
        var openPoint = Make(EntryTypes.Point, "2026-12-05T10:01:00Z", e =>
        {
            e["refersTo"] = note["id"]!.GetValue<string>();
            e["text"] = "follow up";
        });
        var closedNote = Make(EntryTypes.Note, "2026-12-05T10:02:00Z", e => e["text"] = "other origin");
        var closedPoint = Make(EntryTypes.Point, "2026-12-05T10:03:00Z", e =>
        {
            e["refersTo"] = closedNote["id"]!.GetValue<string>();
            e["text"] = "done";
        });
        var close = Make(EntryTypes.StatusChange, "2026-12-05T10:04:00Z", e =>
        {
            e["refersTo"] = closedPoint["id"]!.GetValue<string>();
            e["newStatus"] = Statuses.Closed;
        });
        // Radio 5 is assigned to the open point; radio 4 was assigned and released; radio 3 is
        // assigned to the closed point; radios 1 and 2 were heard from, 2 most recently.
        var assigned5 = Make(EntryTypes.Assignment, "2026-12-05T10:05:00Z", e =>
        {
            e["refersTo"] = openPoint["id"]!.GetValue<string>();
            e["counterpartyId"] = radios[4];
            e["assigned"] = true;
        });
        var assigned4 = Make(EntryTypes.Assignment, "2026-12-05T10:05:30Z", e =>
        {
            e["refersTo"] = openPoint["id"]!.GetValue<string>();
            e["counterpartyId"] = radios[3];
            e["assigned"] = true;
        });
        var released4 = Make(EntryTypes.Assignment, "2026-12-05T10:06:00Z", e =>
        {
            e["refersTo"] = openPoint["id"]!.GetValue<string>();
            e["counterpartyId"] = radios[3];
            e["assigned"] = false;
        });
        var assigned3 = Make(EntryTypes.Assignment, "2026-12-05T10:06:30Z", e =>
        {
            e["refersTo"] = closedPoint["id"]!.GetValue<string>();
            e["counterpartyId"] = radios[2];
            e["assigned"] = true;
        });
        var heard1 = Make(EntryTypes.MessageIn, "2026-12-05T10:07:00Z", e =>
        {
            e["transport"] = Transports.Mesh;
            e["counterpartyId"] = radios[0];
            e["text"] = "ok";
            e["dedupeKey"] = Compose.DedupeKey(HansKey, 1, "ok");
        });
        var heard2 = Make(EntryTypes.MessageIn, "2026-12-05T10:08:00Z", e =>
        {
            e["transport"] = Transports.Mesh;
            e["counterpartyId"] = radios[1];
            e["text"] = "ok";
            e["dedupeKey"] = Compose.DedupeKey(HansKey, 2, "ok");
        });
        var entries = Entry.From([note, openPoint, closedNote, closedPoint, close, assigned5, assigned4, released4, assigned3, heard1, heard2]);

        Assert.Equal([radios[4]], CompanionContacts.AssignedToOpenPoints(entries).Order(StringComparer.Ordinal));
        var order = CompanionContacts.Prioritised(keyed, entries, ContactPolicy.AssignedFirst).Select(e => Fields.RequireString(e, "id")).ToList();
        Assert.Equal([radios[4], radios[1], radios[0], radios[2], radios[3]], order);
        var plain = CompanionContacts.Prioritised(keyed.AsEnumerable().Reverse().ToList(), entries, ContactPolicy.SyncAll).Select(e => Fields.RequireString(e, "id")).ToList();
        Assert.Equal(radios, plain);
    }

    [Fact]
    public void The_name_on_the_companion_is_the_label_cut_at_a_character_boundary()
    {
        Assert.Equal("Hans", CompanionContacts.NameOnCompanion("Hans"));
        var cut = CompanionContacts.NameOnCompanion(new string('ø', 20));
        Assert.Equal(15, cut.Length);
        Assert.Equal(30, Compose.ByteLength(cut));
    }

    [Fact]
    public void The_receipt_window_is_the_estimate_plus_the_margin_within_the_bounds()
    {
        var options = new RadioOptions();
        Assert.Equal(TimeSpan.FromSeconds(5), options.AckWindow(1500));
        Assert.Equal(TimeSpan.FromSeconds(8), options.AckWindow(6000));
        Assert.Equal(TimeSpan.FromSeconds(20), options.AckWindow(60000));
        // The margin alone is above a narrow upper bound: the bound wins (the tests' windows).
        var narrow = new RadioOptions { AckWindowMin = TimeSpan.FromMilliseconds(300), AckWindowMax = TimeSpan.FromMilliseconds(500) };
        Assert.Equal(TimeSpan.FromMilliseconds(500), narrow.AckWindow(1500));
        Assert.Equal(TimeSpan.FromMilliseconds(500), narrow.AckWindow(0));
    }

    [Fact]
    public void The_settings_come_from_the_environment()
    {
        var options = RadioOptions.FromEnvironment(name => name switch
        {
            RadioOptions.RadioVariable => "tcp:localhost:5000",
            RadioOptions.AttemptsVariable => "2",
            RadioOptions.GapSecondsVariable => "0.5",
            RadioOptions.AckMinSecondsVariable => "1",
            RadioOptions.AckMaxSecondsVariable => "4",
            RadioOptions.ContactPolicyVariable => "sync-all",
            _ => null,
        });
        Assert.Equal(2, options.MaxAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(500), options.Gap);
        Assert.Equal(TimeSpan.FromSeconds(1), options.AckWindowMin);
        Assert.Equal(TimeSpan.FromSeconds(4), options.AckWindowMax);
        Assert.Equal(ContactPolicy.SyncAll, options.ContactPolicy);

        var defaults = RadioOptions.FromEnvironment(_ => null);
        Assert.Equal(3, defaults.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(10), defaults.Gap);
        Assert.Equal(TimeSpan.FromSeconds(5), defaults.AckWindowMin);
        Assert.Equal(TimeSpan.FromSeconds(20), defaults.AckWindowMax);
        Assert.Equal(ContactPolicy.AssignedFirst, defaults.ContactPolicy);

        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.AttemptsVariable ? "0" : null));
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.AttemptsVariable ? "11" : null));
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.GapSecondsVariable ? "soon" : null));
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.AckMaxSecondsVariable ? "1" : null));
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.ContactPolicyVariable ? "everything" : null));
    }

    [Fact]
    public void A_sender_is_matched_by_exactly_one_key_prefix()
    {
        Assert.Equal(HansKey, Inbox.FindByKeyPrefix([HansKey, PeterKey], HansKey[..12]));
        Assert.Null(Inbox.FindByKeyPrefix([HansKey, PeterKey], "000000000000"));
        Assert.Null(Inbox.FindByKeyPrefix([HansKey, HansKey[..60] + "ffff"], HansKey[..12]));
        Assert.Equal(HansKey, Inbox.FindByKeyPrefix([HansKey, HansKey], HansKey[..12]));
    }
}
