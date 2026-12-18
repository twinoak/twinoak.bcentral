using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Derive;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// On a box: reads the agent's status.json every 2 s and, when it changed, publishes the merged
// status as the `box` event (the portal's status page is live on it, P4-10) — without
// `power.history`, which only GET /box/status carries (P5-04). Every poll also
// hands the file's `time` block to the HostClock (P4-15): the hub's own clockTrust follows what
// chrony reports, and goes back to unknown when the agent stops writing. The agent's
// low-battery warning (power.shutdown, written once before its clean power-off) becomes one note
// in every open incident, under the hub's own device, so the journal says why the box went down.
// And the agent's record of an update becomes the update's rows in the audit log (P5-19).
public sealed class BoxStatusWatcher : BackgroundService
{
    private const string MetaShutdownNoticed = "box.shutdownNoticedAt";

    private readonly BoxFiles files;
    private readonly BoxStatusReader reader;
    private readonly HubOptions options;
    private readonly SqliteStore store;
    private readonly EventBus events;
    private readonly HomeAssociation home;
    private readonly TimeProvider clock;
    private readonly HostClock hostClock;
    private readonly ILogger<BoxStatusWatcher> logger;

    public BoxStatusWatcher(BoxFiles files, BoxStatusReader reader, HubOptions options, SqliteStore store, EventBus events, HomeAssociation home, TimeProvider clock, HostClock hostClock, ILogger<BoxStatusWatcher> logger)
    {
        this.files = files;
        this.reader = reader;
        this.options = options;
        this.store = store;
        this.events = events;
        this.home = home;
        this.clock = clock;
        this.hostClock = hostClock;
        this.logger = logger;
        hostClock.Changed += reading => this.logger.LogInformation("host time source: {Source} (hub clockTrust {Trust})", HostTimeReading.WordOf(reading.Source), hostClock.ClockTrust);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsBox)
        {
            return;
        }
        string? last = null;
        string? lastRecord = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // The agent's record of an update (P5-19): a row of the audit log for each state it
                // shows and this store has not written. Read first at start, so the slot that came
                // up writes the row that ends the update.
                var record = files.ReadText(files.UpdateRecord);
                if (record is not null && record != lastRecord)
                {
                    // Remembered before it is read: a record that is not JSON is said once.
                    lastRecord = record;
                    var rows = UpdateAudit.Write(store, home.AssociationId, Fields.ParseObject(record), clock.GetUtcNow());
                    if (rows > 0)
                    {
                        logger.LogWarning("box update record: {Rows} audit row(s) written", rows);
                    }
                }
                var text = files.ReadText(files.Status);
                hostClock.Update(text is null ? null : TimeReading(Fields.ParseObject(text)), clock.GetUtcNow());
                if (text is not null && text != last)
                {
                    last = text;
                    var status = reader.Current();
                    events.Publish(home.AssociationId, EventNames.Box, ForEvent(status));
                    NoticeShutdown(status);
                }
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or ArgumentException)
            {
                logger.LogWarning("box status not read: {Error}", error.Message);
            }
            catch (StoreBusyException busy)
            {
                // The store stayed busy (P5-26): the update's rows or the `box` event were not
                // written. Both files are forgotten, so the next poll reads them as new and
                // writes what is missing (UpdateAudit writes each row once, whoever asks).
                last = null;
                lastRecord = null;
                logger.LogWarning("box status not written: {Error}; read again at the next poll", busy.Message);
            }
            try
            {
                await Task.Delay(Limits.BoxStatusPoll, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                return;
            }
        }
    }

    // The status as the `box` event carries it (P5-04): everything but `power.history` — a day of
    // samples, one a minute, in every event to every stream and 10 000 times in the ring is
    // weight nobody reads. GET /box/status carries the history; the event carries the reading
    // (`power.percent`, `power.at`) the page adds to it.
    public static JsonObject ForEvent(JsonObject status)
    {
        var copy = Fields.Clone(status);
        if (copy["power"] is JsonObject power)
        {
            power.Remove("history");
        }
        return copy;
    }

    // The agent's `time` block as a reading: source, stratum, offset and the block's own `at`
    // (the file's `at` when the block has none). Null without a time block.
    public static HostTimeReading? TimeReading(JsonObject status)
    {
        if (status["time"] is not JsonObject time)
        {
            return null;
        }
        var at = Fields.String(time, "at") ?? Fields.String(status, "at");
        if (at is null || !Timestamps.TryParse(at, out var readAt))
        {
            return null;
        }
        var offset = time["offsetMs"];
        return new HostTimeReading(
            HostTimeReading.SourceOf(Fields.String(time, "source")),
            (int?)Fields.Integer(time, "stratum"),
            offset is JsonValue value && value.TryGetValue<double>(out var ms) ? ms : null,
            readAt);
    }

    // One note per power-off, in every open incident: the agent's `shutdown.at` is the key. The
    // mark and the notes are one transaction (P5-30): a store that refuses it leaves neither, and
    // the next poll (the loop forgets the file on StoreBusyException) writes both. The `entry`
    // events go out after the commit; one the store refuses is said in a line, and a client reads
    // the note at its next round.
    private void NoticeShutdown(JsonObject status)
    {
        if (status["power"] is not JsonObject power || power["shutdown"] is not JsonObject shutdown)
        {
            return;
        }
        var at = Fields.String(shutdown, "at");
        if (at is null || store.GetMeta(MetaShutdownNoticed) == at)
        {
            return;
        }
        var percent = Fields.Integer(shutdown, "percent");
        var text = percent is null
            ? "The box's battery is low: the box agent is powering the box off cleanly."
            : $"The box's battery is at {percent} %: the box agent is powering the box off cleanly.";
        var now = clock.GetUtcNow();
        var drafts = new List<JsonObject>();
        foreach (var incident in store.AllIncidents(home.AssociationId))
        {
            var incidentId = Fields.RequireString(incident, "id");
            if (!StatusChain.IsIncidentOpen(Core.Journal.Entry.From(store.EntriesReferringTo(home.AssociationId, incidentId)), incidentId))
            {
                continue;
            }
            drafts.Add(new JsonObject
            {
                ["incidentId"] = incidentId,
                ["timestamp"] = Timestamps.Wire(now),
                ["clockTrust"] = hostClock.ClockTrust,
                ["operator"] = Compose.HubOperator,
                ["type"] = EntryTypes.Note,
                ["text"] = text,
            });
        }
        var notes = store.Transact(writer =>
        {
            var stored = drafts.Select(draft => writer.AppendHubEntry(home.AssociationId, draft)).ToList();
            writer.PutMeta(MetaShutdownNoticed, at);
            return stored;
        });
        logger.LogWarning("box agent reports a low battery power-off at {At}; {Count} note(s) written", at, notes.Count);
        foreach (var note in notes)
        {
            try
            {
                events.Publish(home.AssociationId, EventNames.Entry, note);
            }
            catch (StoreBusyException busy)
            {
                logger.LogWarning("the shutdown note's `entry` event was not published: {Error}", busy.Message);
            }
        }
    }
}
