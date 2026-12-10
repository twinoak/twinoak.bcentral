using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Events;

// GET /events: text/event-stream with the session cookie. Resume with Last-Event-ID (header or the
// lastEventId query) replays from the ring; an id older than the ring holds gets `reset` first; a
// heartbeat every 15 s carries the hub's current sequence as its id.
public static class EventsRoute
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/events", Stream)
            .Operation("streamEvents", [(200, "EventStreamMessage"), (401, "Error"), (503, "Error")], query: ["lastEventId"], headers: ["Last-Event-ID"]);
    }

    private static async Task Stream(HttpContext context, SqliteStore store, EventBus bus, Sessions sessions, TimeProvider clock)
    {
        var (session, error) = Guard.Device(context);
        if (error is not null)
        {
            await error.ExecuteAsync(context);
            return;
        }
        var (lastEventId, idError) = LastEventId(context);
        if (idError is not null)
        {
            await idError.ExecuteAsync(context);
            return;
        }

        // Subscribed before the headers go out, so a client that has its 200 is on the bus.
        var associationId = session!.AssociationId;
        var subscription = bus.Subscribe(associationId, session.DeviceId);
        var lastWritten = 0L;
        try
        {
            var response = context.Response;
            response.StatusCode = 200;
            response.ContentType = "text/event-stream; charset=utf-8";
            response.Headers.CacheControl = "no-cache";
            response.Headers["X-Accel-Buffering"] = "no";
            await response.StartAsync(context.RequestAborted);
            // A comment line first, so the client has its response (and a proxy its first
            // bytes) before the first event or heartbeat.
            await response.Body.WriteAsync(Encoding.UTF8.GetBytes(": connected\n\n"), context.RequestAborted);
            await response.Body.FlushAsync(context.RequestAborted);

            if (lastEventId is not null)
            {
                lastWritten = await Replay(context, store, associationId, lastEventId.Value);
            }
            using var aborted = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, subscription.Closed);
            while (!aborted.IsCancellationRequested)
            {
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(aborted.Token);
                tick.CancelAfter(Limits.Heartbeat);
                var open = false;
                try
                {
                    open = await subscription.Channel.Reader.WaitToReadAsync(tick.Token);
                }
                catch (OperationCanceledException) when (!aborted.IsCancellationRequested)
                {
                    // The heartbeat: the stream's own check that the session still stands.
                    if (!sessions.StillValid(session, clock.GetUtcNow()))
                    {
                        break;
                    }
                    await Write(context, Math.Max(lastWritten, store.EventSeq()), EventNames.Heartbeat, Fields.Serialize(new JsonObject { ["at"] = Timestamps.Wire(clock.GetUtcNow()) }));
                    continue;
                }
                if (!open)
                {
                    break;
                }
                while (subscription.Channel.Reader.TryRead(out var row))
                {
                    if (row.Seq <= lastWritten)
                    {
                        continue;
                    }
                    await Write(context, row.Seq, row.Event, row.Data);
                    lastWritten = row.Seq;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The client went away.
        }
        finally
        {
            bus.Unsubscribe(subscription);
        }
    }

    // Everything after `after` from the ring, `reset` first when the ring no longer reaches back
    // that far. Returns the last sequence written.
    private static async Task<long> Replay(HttpContext context, SqliteStore store, string associationId, long after)
    {
        var lastWritten = after;
        var oldest = store.OldestEventSeq(associationId);
        var current = store.EventSeq();
        if (oldest is not null && after < oldest.Value - 1 && after < current)
        {
            await Write(context, current, EventNames.Reset, Fields.Serialize(new JsonObject { ["oldestEventSeq"] = oldest.Value }));
        }
        while (true)
        {
            var page = store.EventsAfter(associationId, lastWritten, Limits.ReplayPage);
            foreach (var row in page)
            {
                await Write(context, row.Seq, row.Event, row.Data);
                lastWritten = row.Seq;
            }
            if (page.Count < Limits.ReplayPage)
            {
                return lastWritten;
            }
        }
    }

    private static async Task Write(HttpContext context, long id, string eventName, string data)
    {
        var text = "id: " + id.ToString(CultureInfo.InvariantCulture) + "\nevent: " + eventName + "\ndata: " + data + "\n\n";
        await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(text), context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    private static (long? Value, IResult? Error) LastEventId(HttpContext context)
    {
        var text = context.Request.Headers["Last-Event-ID"].FirstOrDefault() ?? context.Request.Query["lastEventId"].FirstOrDefault();
        if (text is null)
        {
            return (null, null);
        }
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return (null, Errors.InvalidBody("/lastEventId", "Last-Event-ID must be a non-negative integer."));
        }
        return (value, null);
    }
}
