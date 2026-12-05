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
        Assert.Equal("2026-10-28T19:05:12Z", heard[Fixtures.Hans]);
        Assert.Single(heard);
    }

    [Fact]
    public void Sorted_oldest_first_is_the_walkthrough_order()
    {
        var shuffled = Enumerable.Reverse(Walkthrough).ToList();
        Assert.Equal(Walkthrough.Select(e => e.DeviceSeq), StatusChain.SortedOldestFirst(shuffled).Select(e => e.DeviceSeq));
    }
}
