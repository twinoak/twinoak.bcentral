using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;
using Xunit;
using Wait = BCentral.Hub.Tests.Radio.Wait;

namespace BCentral.Hub.Tests.Http;

// P5-26 at the routes: a push is not kept out by a writer that never pauses, and a store that
// stays busy past its wait is 503 store_unavailable with Retry-After — never a 500.
public sealed class StoreBusyTests
{
    // One thread writes the hub's own entries without a pause — what the test that failed on
    // `main` does, and what a peer round or a radio's inbox does to a tablet's push. Another
    // client makes 200 pushes. Each succeeds, and the gate's own count says why: while a push's
    // write stood in the queue, the loop's thread was given at most one more turn (the one it
    // may have been waiting for itself), never a second.
    [Fact]
    public async Task Two_hundred_pushes_succeed_beside_a_writer_that_never_pauses_and_none_waits_more_than_one_turn_of_it()
    {
        using var hub = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var association = hub.HomeAssociationId;
        var incident = Ulids.New();
        await client.Push(Fixtures.Envelope(client.DeviceId!, [Incident(incident, client.DeviceId!)], [], []));

        var turns = new ConcurrentQueue<WriterTurn>();
        hub.Store.Writers.Watch = turns.Enqueue;
        var stop = false;
        var writes = 0;
        Exception? loopFailed = null;
        var loop = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref stop))
                {
                    hub.Store.AppendHubEntry(association, HubNote(incident, "skriver " + writes.ToString(CultureInfo.InvariantCulture)));
                    Interlocked.Increment(ref writes);
                }
            }
            catch (Exception error)
            {
                loopFailed = error;
            }
        });
        loop.Start();
        try
        {
            await Wait.Until(() => Volatile.Read(ref writes) >= 5, "the loop to be writing");
            for (var seq = 1; seq <= 200; seq++)
            {
                // Push throws on anything but 200.
                var answer = await client.Push(Fixtures.Envelope(client.DeviceId!, [], [], [Note(client.DeviceId!, seq, incident)]));
                Assert.Equal(1, (int)answer["accepted"]!.GetValue<long>());
            }
        }
        finally
        {
            Volatile.Write(ref stop, true);
            Assert.True(loop.Join(Wait.Limit));
            hub.Store.Writers.Watch = null;
        }
        Assert.Null(loopFailed);

        var seen = turns.ToList();
        var loopTurns = seen.Where(turn => turn.Thread == loop.ManagedThreadId).Select(turn => turn.Number).OrderBy(number => number).ToList();
        var others = seen.Where(turn => turn.Thread != loop.ManagedThreadId).ToList();
        Assert.True(loopTurns.Count >= 200, $"the loop wrote only {loopTurns.Count} times: it was not a writer without a pause");
        var waited = others.Where(turn => turn.Waited).ToList();
        Assert.True(waited.Count > 0, "no write of a push ever stood in the queue: the loop was not in anybody's way");
        var most = 0;
        foreach (var turn in waited)
        {
            var between = loopTurns.Count(number => number > turn.Asked && number < turn.Number);
            most = Math.Max(most, between);
        }
        Assert.InRange(most, 0, 1);
        // All 200 are in the journal, beside what the loop wrote.
        Assert.Equal(200, hub.Store.AllEntries(association).Count(entry => Fields.String(entry, "deviceId") == client.DeviceId));
        Assert.DoesNotContain(hub.Logs.Lines, line => line.Contains("database is locked", StringComparison.Ordinal) || line.Contains("store_unavailable", StringComparison.Ordinal));
    }

    // The gate is held past a limit the test sets short. The push answers 503 store_unavailable
    // with Retry-After (the store's wait, also in details), nothing of it was written, a read
    // answers meanwhile, and the same push goes through once the gate is free.
    [Fact]
    public async Task A_push_that_waits_past_the_limit_is_503_store_unavailable_with_Retry_After_and_nothing_is_written()
    {
        using var hub = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword();
        var association = hub.HomeAssociationId;
        var incident = Ulids.New();
        await client.Push(Fixtures.Envelope(client.DeviceId!, [Incident(incident, client.DeviceId!)], [], []));
        var note = Note(client.DeviceId!, 1, incident);
        var second = Ulids.New();
        var envelope = Fixtures.Envelope(client.DeviceId!, [Incident(second, client.DeviceId!)], [], [note]);
        client.SignOwn(envelope);
        var eventsBefore = hub.Store.EventSeq();
        var auditBefore = hub.Store.AuditPage(association, null, 100).Count;

        hub.Store.Writers.Wait = TimeSpan.FromMilliseconds(300);
        using var inside = new ManualResetEventSlim();
        using var mayGo = new ManualResetEventSlim();
        Exception? holderFailed = null;
        var holder = new Thread(() =>
        {
            try
            {
                hub.Store.Transact(_ =>
                {
                    inside.Set();
                    Assert.True(mayGo.Wait(Wait.Limit));
                });
            }
            catch (Exception error)
            {
                holderFailed = error;
            }
        });
        holder.Start();
        try
        {
            Assert.True(inside.Wait(Wait.Limit));

            var refused = await client.Post("/sync/entries", envelope);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.Equal(SqliteStore.BusyTimeoutSeconds.ToString(CultureInfo.InvariantCulture), refused.Headers.GetValues("Retry-After").Single());
            var body = await HubClient.Json(refused);
            Assert.Equal(ErrorCodes.StoreUnavailable, Fields.RequireString(body, "code"));
            Assert.Equal(SqliteStore.BusyTimeoutSeconds, (int)body["details"]!["retryAfterSeconds"]!.GetValue<long>());
            // The answer is the hub's own, with its headers, and says nothing of SQLite.
            Assert.Equal("nosniff", refused.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.DoesNotContain("SQLite", Fields.Serialize(body), StringComparison.OrdinalIgnoreCase);

            // A reader does not wait: the summary answers while the gate is still held.
            Assert.Equal(HttpStatusCode.OK, (await client.Get("/sync/summary")).StatusCode);
            Assert.False(mayGo.IsSet);
        }
        finally
        {
            mayGo.Set();
            Assert.True(holder.Join(Wait.Limit));
        }
        Assert.Null(holderFailed);

        // Nothing was written: no entry, no incident, no event, no audit row.
        Assert.Null(hub.Store.Entry(association, Fields.RequireString(note, "id")));
        Assert.Null(hub.Store.Incident(association, second));
        Assert.Equal(eventsBefore, hub.Store.EventSeq());
        Assert.Equal(auditBefore, hub.Store.AuditPage(association, null, 100).Count);
        Assert.Contains(hub.Logs.Lines, line => line.Contains("answered 503 store_unavailable", StringComparison.Ordinal));
        Assert.DoesNotContain(hub.Logs.Lines, line => line.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase));

        // The client sends the same request again, as the answer says.
        var again = await client.Post("/sync/entries", envelope);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(2, (int)(await HubClient.Json(again))["accepted"]!.GetValue<long>());
        Assert.NotNull(hub.Store.Entry(association, Fields.RequireString(note, "id")));
    }

    private static JsonObject Incident(string id, string deviceId)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = "Strømafbrydelse",
            ["createdAt"] = "2026-12-06T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = deviceId,
            ["updatedAt"] = "2026-12-06T10:00:00Z",
            ["createdBy"] = "Thomas",
        };
    }

    private static JsonObject Note(string deviceId, long seq, string incidentId)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = deviceId,
            ["deviceSeq"] = seq,
            ["incidentId"] = incidentId,
            ["timestamp"] = "2026-12-06T10:05:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.Note,
            ["text"] = "note " + seq.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static JsonObject HubNote(string incidentId, string text)
    {
        return new JsonObject
        {
            ["incidentId"] = incidentId,
            ["timestamp"] = "2026-12-06T11:00:00Z",
            ["clockTrust"] = ClockTrusts.Ntp,
            ["operator"] = "hub",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }
}
