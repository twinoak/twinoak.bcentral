using System.Text.Json.Nodes;
using BCentral.Hub.Core.Derive;
using BCentral.Hub.Core.Journal;
using Xunit;

namespace BCentral.Hub.Tests;

// The derivations against the walkthrough, asserting what the app's status.test.ts and
// journalView.test.ts assert: the order is delivered, the courier record has no status, the
// incident is closed, one closed point on the courier record, nothing undelivered.
public sealed class DeriveTests
{
    private static readonly IReadOnlyList<Entry> Walkthrough = Fixtures.WalkthroughParsed();

    private static Entry Find(string id)
    {
        return Walkthrough.First(e => e.Id == id);
    }

    private static Entry Change(int seq, string at, string to, string? refersTo = null, string? deviceId = null, string? id = null, string? text = null)
    {
        var json = new JsonObject
        {
            ["id"] = id ?? Fixtures.Id(seq),
            ["incidentId"] = Fixtures.Incident,
            ["deviceId"] = deviceId ?? Fixtures.Device,
            ["deviceSeq"] = seq,
            ["timestamp"] = at,
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.StatusChange,
            ["refersTo"] = refersTo ?? Fixtures.W.Order1,
            ["newStatus"] = to,
        };
        if (text is not null)
        {
            json["text"] = text;
        }
        return Entry.From(json);
    }

    private static Entry MessageOut(string id, string transport = Transports.Mesh, string at = "2026-10-28T19:00:00Z", string counterparty = Fixtures.Hans)
    {
        return Entry.From(new JsonObject
        {
            ["id"] = id,
            ["incidentId"] = Fixtures.Incident,
            ["deviceId"] = Fixtures.Device,
            ["deviceSeq"] = 1,
            ["timestamp"] = at,
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.MessageOut,
            ["transport"] = transport,
            ["counterpartyId"] = counterparty,
            ["text"] = "Meld status",
        });
    }

    [Fact]
    public void The_walkthrough_order_is_delivered_the_courier_record_has_no_status_the_incident_is_closed()
    {
        var order1 = Find(Fixtures.W.Order1);
        var courier = Find(Fixtures.W.Courier2);
        Assert.True(StatusChain.HasStatusChain(order1));
        Assert.False(StatusChain.HasStatusChain(courier));
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(Walkthrough, order1));
        Assert.Null(StatusChain.StatusOf(Walkthrough, courier));
        Assert.DoesNotContain(Walkthrough, e => e.Type == EntryTypes.StatusChange && e.RefersTo == courier.Id);
        Assert.Equal(Statuses.Closed, StatusChain.LatestStatusChange(Walkthrough, Fixtures.Incident)?.NewStatus);
        Assert.False(StatusChain.IsIncidentOpen(Walkthrough, Fixtures.Incident));
        Assert.True(StatusChain.IsIncidentOpen(Walkthrough.Where(e => e.Id != Fixtures.W.IncidentClosed), Fixtures.Incident));
        // A stored pending changes nothing.
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(Walkthrough.Where(e => e.Id != Fixtures.W.Order1Pending), order1));
    }

    [Fact]
    public void The_walkthrough_point_sits_on_the_courier_record_closed_with_its_reason()
    {
        var views = Points.PointsFor(Walkthrough);
        var view = Assert.Single(views);
        Assert.Same(view, Points.PointOf(views, Fixtures.W.Courier2));
        Assert.Equal("Peter med pumpe til nr 4 — tilbage?", view.Title);
        Assert.Equal(PointStates.Closed, view.State);
        Assert.Equal("2026-10-28T19:40:00Z", view.ClosedAt);
        Assert.Equal("Peter tilbage 19:40, pumpen afleveret", view.Reason);
        Assert.Equal("Thomas", view.ClosedBy);
        Assert.Equal(Fixtures.W.Courier2, view.Origin?.Id);
        Assert.Equal("2026-10-28T19:10:00Z", view.OpenedAt);
        Assert.Equal("2026-10-28T19:40:00Z", view.ChangedAt);
        Assert.Empty(Points.OpenPoints(views));

        // Reopened: open again, from the reopening.
        var reopened = Change(90, "2026-10-28T19:50:00Z", Statuses.Reopened, refersTo: Fixtures.W.Courier2Point);
        var again = Points.PointsFor([.. Walkthrough, reopened]);
        Assert.Equal(PointStates.Open, again[0].State);
        Assert.Equal("2026-10-28T19:50:00Z", again[0].OpenedAt);
        Assert.Null(again[0].ClosedAt);
        Assert.Single(Points.OpenPoints(again));
    }

    private static Entry Assignment(int seq, string at, string pointId, string registerEntryId, bool assigned)
    {
        return Entry.From(new JsonObject
        {
            ["id"] = Fixtures.Id(seq),
            ["incidentId"] = Fixtures.Incident,
            ["deviceId"] = Fixtures.Device,
            ["deviceSeq"] = seq,
            ["timestamp"] = at,
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Thomas",
            ["type"] = EntryTypes.Assignment,
            ["refersTo"] = pointId,
            ["counterpartyId"] = registerEntryId,
            ["assigned"] = assigned,
        });
    }

    [Fact]
    public void The_walkthrough_assigns_Hans_to_the_point_and_tags_his_message_with_it()
    {
        // The current assignments: the latest entry per pair says true; before it, nothing.
        Assert.Equal([Fixtures.W.Courier2Point], Assignments.CurrentAssignments(Walkthrough, Fixtures.Hans, null));
        Assert.Equal([Fixtures.W.Courier2Point], Assignments.CurrentAssignments(Walkthrough, Fixtures.Hans, Timestamps.Parse("2026-10-28T19:10:30Z")));
        Assert.Empty(Assignments.CurrentAssignments(Walkthrough, Fixtures.Hans, Timestamps.Parse("2026-10-28T19:10:00Z")));
        Assert.Empty(Assignments.CurrentAssignments(Walkthrough, Fixtures.Id(60), null));
        Assert.Equal([Fixtures.Hans], Assignments.AssignedContacts(Walkthrough, Fixtures.W.Courier2Point));
        var tagged = Find(Fixtures.W.TaggedIn);
        Assert.Equal([Fixtures.W.Courier2Point], tagged.PointIds);
        Assert.Equal(tagged.PointIds, Assignments.IncomingTags(Walkthrough, Fixtures.Hans, tagged.Timestamp));
        Assert.Null(Assignments.IncomingTags(Walkthrough, Fixtures.Id(60), tagged.Timestamp));
        Assert.Empty(Find(Fixtures.W.Order1).PointIds);
        Assert.True(Find(Fixtures.W.HansAssigned).Assigned);
        Assert.Null(Find(Fixtures.W.Order1).Assigned);

        // Released at 19:45: untagged from then on; assigned to a second point too: both, in id
        // order; the latest entry per pair wins whatever the order read.
        var released = Assignment(90, "2026-10-28T19:45:00Z", Fixtures.W.Courier2Point, Fixtures.Hans, false);
        Assert.Empty(Assignments.CurrentAssignments([.. Walkthrough, released], Fixtures.Hans, null));
        Assert.Equal([Fixtures.W.Courier2Point], Assignments.CurrentAssignments([.. Walkthrough, released], Fixtures.Hans, Timestamps.Parse("2026-10-28T19:44:59Z")));
        var second = Assignment(91, "2026-10-28T19:46:00Z", Fixtures.Id(70), Fixtures.Hans, true);
        var again = Assignment(92, "2026-10-28T19:47:00Z", Fixtures.W.Courier2Point, Fixtures.Hans, true);
        Assert.Equal([Fixtures.W.Courier2Point, Fixtures.Id(70)], Assignments.CurrentAssignments([again, second, released, .. Walkthrough], Fixtures.Hans, null));
        Assert.Equal([Fixtures.Hans], Assignments.AssignedContacts([again, second, released, .. Walkthrough], Fixtures.Id(70)));
    }

    [Fact]
    public void Nothing_in_the_walkthrough_is_undelivered_and_a_waiting_order_is()
    {
        Assert.Empty(Undelivered.UndeliveredFor(Walkthrough));

        var order = MessageOut(Fixtures.Id(1), at: "2026-10-28T20:00:00Z");
        var sent = Change(2, "2026-10-28T20:00:02Z", Statuses.Sent, refersTo: order.Id);
        var groups = Undelivered.UndeliveredFor([.. Walkthrough, order, sent]);
        var group = Assert.Single(groups);
        Assert.Equal(Fixtures.Hans, group.CounterpartyId);
        var item = Assert.Single(group.Items);
        Assert.Equal(Statuses.Sent, item.Status);
        Assert.False(item.GivenUp);
        Assert.Equal("Meld status", item.Text);

        var givenUp = Change(3, "2026-10-28T20:05:00Z", Statuses.GivenUp, refersTo: order.Id, text: "no answer");
        var flagged = Undelivered.UndeliveredFor([.. Walkthrough, order, sent, givenUp]);
        Assert.True(flagged[0].Items[0].GivenUp);

        var delivered = Change(4, "2026-10-28T20:06:00Z", Statuses.Delivered, refersTo: order.Id);
        Assert.Empty(Undelivered.UndeliveredFor([.. Walkthrough, order, sent, givenUp, delivered]));

        // A record by phone is never an item; a second recipient makes a second group, oldest first.
        var byPhone = MessageOut(Fixtures.Id(5), Transports.Phone, "2026-10-28T19:30:00Z");
        var other = MessageOut(Fixtures.Id(6), at: "2026-10-28T19:45:00Z", counterparty: Fixtures.Id(60));
        var two = Undelivered.UndeliveredFor([.. Walkthrough, order, sent, byPhone, other]);
        Assert.Equal([Fixtures.Id(60), Fixtures.Hans], two.Select(g => g.CounterpartyId));
        Assert.Equal(Statuses.Pending, two[0].Items[0].Status);
    }

    // P5-17 (open-questions 4.6): one undelivered rule. contract/fixtures/undelivered.json is
    // read by this test and by the app's (store/undeliveredFixture.test.ts); both must derive
    // the list the fixture states — a given-up message that was then sent another way has left it.
    [Fact]
    public void The_shared_fixture_gives_the_list_it_states_and_a_handed_over_message_has_left_it()
    {
        var fixture = Fields.ParseObject(File.ReadAllText(Path.Combine(Fixtures.ContractDirectory, "fixtures", "undelivered.json")));
        var journal = (JsonObject)fixture["journal"]!;
        Assert.Null(Fixtures.Validator.Check(BCentral.Hub.Core.Validation.SchemaShape.Envelope, journal));
        var reasons = (JsonObject)fixture["handoffReasons"]!;
        Assert.Equal(Handoff.Courier, Fields.String(reasons, Transports.Courier));
        Assert.Equal(Handoff.Phone, Fields.String(reasons, Transports.Phone));
        Assert.Equal(Handoff.Verbal, Fields.String(reasons, Transports.Verbal));
        Assert.Equal(3, reasons.Count);

        var entries = Entry.From(journal["entries"]!.AsArray().Select(node => (JsonObject)node!).ToList());
        var derived = new JsonArray(Undelivered.UndeliveredFor(entries).Select(group => (JsonNode)new JsonObject
        {
            ["counterpartyId"] = group.CounterpartyId,
            ["items"] = new JsonArray(group.Items.Select(item => (JsonNode)new JsonObject
            {
                ["messageId"] = item.Message.Id,
                ["text"] = item.Text,
                ["status"] = item.Status,
                ["givenUp"] = item.GivenUp,
            }).ToArray()),
        }).ToArray());
        Assert.Equal(Fields.Serialize(fixture["undelivered"]!), Fields.Serialize(derived));

        // The handed-over messages are still given up in the journal: they left the list, not the chain.
        var handedOver = fixture["handedOver"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        Assert.NotEmpty(handedOver);
        foreach (var id in handedOver)
        {
            var message = entries.First(entry => entry.Id == id);
            Assert.Equal(Statuses.GivenUp, StatusChain.StatusOf(entries, message));
            Assert.True(Handoff.IsHandedOver(entries, message));
        }
        // Whatever order the entries are read in.
        var reversed = entries.Reverse().ToList();
        Assert.Equal(
            Undelivered.UndeliveredFor(entries).SelectMany(group => group.Items).Select(item => item.Message.Id),
            Undelivered.UndeliveredFor(reversed).SelectMany(group => group.Items).Select(item => item.Message.Id));
    }

    // P5-27 (open-questions 4.39): one rule for which operation is "the" open one.
    // contract/fixtures/open-operations.json is read by this test and by the app's
    // (store/openOperationsFixture.test.ts): each case is a journal, the open operations in the
    // rule's order with the time each has been open since, and the one to pick.
    [Fact]
    public void The_shared_cases_give_the_open_operation_each_states_whatever_the_order_read()
    {
        var fixture = Fields.ParseObject(File.ReadAllText(Path.Combine(Fixtures.ContractDirectory, "fixtures", "open-operations.json")));
        var cases = fixture["cases"]!.AsArray().Select(node => (JsonObject)node!).ToList();
        Assert.Equal(
            ["none open", "one open", "two never closed", "one reopened after the other was created", "equal times", "three open"],
            cases.Select(each => Fields.RequireString(each, "name")));
        foreach (var each in cases)
        {
            var name = Fields.RequireString(each, "name");
            var journal = (JsonObject)each["journal"]!;
            Assert.Null(Fixtures.Validator.Check(BCentral.Hub.Core.Validation.SchemaShape.Envelope, journal));
            var incidents = journal["incidents"]!.AsArray().Select(node => (JsonObject)node!).ToList();
            var entries = Entry.From(journal["entries"]!.AsArray().Select(node => (JsonObject)node!).ToList());
            var stated = each["open"]!.AsArray().Select(node => (JsonObject)node!).ToList();
            var pick = each["pick"]?.GetValue<string>();

            var forwards = OpenOperations.Of(incidents, entries);
            var backwards = OpenOperations.Of(Enumerable.Reverse(incidents), entries.Reverse().ToList());
            // Read by incident, as the hub's inbox reads the store.
            var indexed = OpenOperations.Of(incidents, id => entries.Where(entry => entry.RefersTo == id).ToList());
            foreach (var derived in new[] { forwards, backwards, indexed })
            {
                Assert.True(stated.Select(open => Fields.RequireString(open, "id")).SequenceEqual(derived.Select(open => open.Id)), name);
                Assert.True(stated.Select(open => Timestamps.Parse(Fields.RequireString(open, "openSince"))).SequenceEqual(derived.Select(open => open.OpenSince)), name);
                Assert.Equal(pick, derived.FirstOrDefault()?.Id);
            }
            // Open by this rule is open by the status chain, and nothing else is.
            foreach (var incident in incidents)
            {
                var id = Fields.RequireString(incident, "id");
                Assert.Equal(StatusChain.IsIncidentOpen(entries, id), forwards.Any(open => open.Id == id));
            }
        }
    }

    [Fact]
    public void Status_follows_the_chain_whatever_the_order_read_and_delivered_is_the_end()
    {
        var message = MessageOut(Fixtures.W.Order1);
        var chain = new List<Entry>
        {
            Change(1, "2026-10-28T19:00:00Z", Statuses.Pending),
            Change(2, "2026-10-28T19:00:02Z", Statuses.Sent),
            Change(3, "2026-10-28T19:00:09Z", Statuses.Delivered),
        };
        Assert.Equal(Statuses.Pending, StatusChain.StatusOf([], message));
        Assert.Equal(Statuses.Pending, StatusChain.StatusOf(chain.Take(1), message));
        Assert.Equal(Statuses.Sent, StatusChain.StatusOf(chain.Take(2), message));
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(chain, message));
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(Enumerable.Reverse(chain), message));
    }

    [Fact]
    public void Given_up_goes_back_to_sent_on_a_retry()
    {
        var message = MessageOut(Fixtures.W.Order1);
        var chain = new List<Entry>
        {
            Change(1, "2026-10-28T19:00:00Z", Statuses.Sent),
            Change(2, "2026-10-28T19:04:00Z", Statuses.GivenUp),
        };
        Assert.Equal(Statuses.GivenUp, StatusChain.StatusOf(chain, message));
        chain.Add(Change(3, "2026-10-28T19:06:00Z", Statuses.Sent));
        Assert.Equal(Statuses.Sent, StatusChain.StatusOf(chain, message));
        chain.Add(Change(4, "2026-10-28T19:06:30Z", Statuses.Delivered));
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(chain, message));
    }

    [Fact]
    public void Timestamp_first_then_deviceSeq_then_id_and_instants_not_strings()
    {
        var message = MessageOut(Fixtures.W.Order1);
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(
            [Change(9, "2026-10-28T19:00:00Z", Statuses.Sent), Change(2, "2026-10-28T19:00:01Z", Statuses.Delivered)], message));

        var tie = new[] { Change(3, "2026-10-28T19:00:00Z", Statuses.Delivered), Change(2, "2026-10-28T19:00:00Z", Statuses.Sent) };
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(tie, message));
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(tie.Reverse(), message));

        // Same instant, different spelling: deviceSeq decides.
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(
            [Change(1, "2026-10-28T21:00:00+02:00", Statuses.Sent), Change(2, "2026-10-28T19:00:00Z", Statuses.Delivered)], message));
        // 19:00:01Z is after 19:00:00Z however it is spelled.
        Assert.Equal(Statuses.Sent, StatusChain.StatusOf(
            [Change(1, "2026-10-28T19:00:01Z", Statuses.Sent), Change(2, "2026-10-28T21:00:00+02:00", Statuses.Delivered)], message));

        // Two devices tie on both: the id decides.
        var across = new[]
        {
            Change(1, "2026-10-28T19:00:00Z", Statuses.Sent, id: Fixtures.Id(1)),
            Change(1, "2026-10-28T19:00:00Z", Statuses.Delivered, id: Fixtures.Id(2), deviceId: "01JB8ZK3QX9V2M4N6P8R0T2W00"),
        };
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(across, message));
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(across.Reverse(), message));
    }

    [Fact]
    public void A_record_by_phone_courier_or_verbal_has_no_status_and_messages_stay_apart()
    {
        foreach (var transport in new[] { Transports.Phone, Transports.Courier, Transports.Verbal })
        {
            var plain = MessageOut(Fixtures.Id(9), transport);
            Assert.Null(StatusChain.StatusOf([], plain));
            Assert.Null(StatusChain.StatusOf([Change(1, "2026-10-28T19:00:00Z", Statuses.Sent, refersTo: plain.Id)], plain));
        }
        var message = MessageOut(Fixtures.W.Order1);
        var other = MessageOut(Fixtures.W.Courier2);
        var entries = new[]
        {
            Change(1, "2026-10-28T19:00:00Z", Statuses.Sent),
            Change(2, "2026-10-28T19:30:00Z", Statuses.Delivered, refersTo: other.Id),
        };
        Assert.Equal(Statuses.Sent, StatusChain.StatusOf(entries, message));
        Assert.Equal(Statuses.Delivered, StatusChain.StatusOf(entries, other));
    }

    [Fact]
    public void The_current_text_is_the_latest_correction_by_ulid()
    {
        var note = Find(Fixtures.W.Note);
        var first = Find(Fixtures.W.NoteCorrection);
        var secondJson = Fields.Clone(first.Json);
        secondJson["id"] = "01JB8ZK3QX9V2M4N6P8R0T2W99";
        secondJson["deviceSeq"] = 14;
        secondJson["timestamp"] = "2026-10-28T19:30:00Z";
        secondJson["text"] = "Det var kommunens vagt";
        var second = Entry.From(secondJson);

        Assert.Equal("Ringede til forsyningen, kø, ingen svar", Corrections.CurrentText(note, (IReadOnlyList<Entry>?)null));
        Assert.Equal("Det var kommunens vagt", Corrections.CurrentText(note, [first, second]));
        Assert.Equal("Det var kommunens vagt", Corrections.CurrentText(note, [second, first]));
        var byTarget = Corrections.ByTarget([.. Walkthrough, second]);
        Assert.Equal([first.Id, second.Id], byTarget[note.Id].Select(e => e.Id));
        Assert.Equal("Det var kommunens vagt", Corrections.CurrentText(note, byTarget));
    }

    [Fact]
    public void Last_heard_from_is_the_latest_message_in_per_contact()
    {
        var heard = Undelivered.LastHeardFrom(Walkthrough);
        Assert.Equal("2026-10-28T19:12:00Z", heard[Fixtures.Hans]);
        Assert.Single(heard);
    }

    [Fact]
    public void Sorted_oldest_first_is_the_walkthrough_order()
    {
        // By timestamp, not by deviceSeq: the two P4-14 entries (12, 13) were appended to the file
        // but happened at 19:10:30 and 19:12, between the point (8) and its closing (9).
        var shuffled = Enumerable.Reverse(Walkthrough).ToList();
        Assert.Equal([1L, 2, 3, 4, 5, 6, 7, 8, 12, 13, 9, 10, 11], StatusChain.SortedOldestFirst(shuffled).Select(e => e.DeviceSeq));
    }
}
