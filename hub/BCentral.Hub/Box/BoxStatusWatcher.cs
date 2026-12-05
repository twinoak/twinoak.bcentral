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
// status as the `box` event (the portal's status page is live on it, P4-10). The agent's
// low-battery warning (power.shutdown, written once before its clean power-off) becomes one note
// in every open incident, under the hub's own device, so the journal says why the box went down.
public sealed class BoxStatusWatcher : BackgroundService
{
    private const string MetaShutdownNoticed = "box.shutdownNoticedAt";

    private readonly BoxFiles files;
    private readonly BoxStatusReader reader;
    private readonly HubOptions options;
    private readonly SqliteStore store;
    private readonly EventBus events;
    private readonly HomeAssociation home;
    private readonly IClock clock;
    private readonly ILogger<BoxStatusWatcher> logger;

    public BoxStatusWatcher(BoxFiles files, BoxStatusReader reader, HubOptions options, SqliteStore store, EventBus events, HomeAssociation home, IClock clock, ILogger<BoxStatusWatcher> logger)
    {
        this.files = files;
        this.reader = reader;
        this.options = options;
        this.store = store;
        this.events = events;
        this.home = home;
        this.clock = clock;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsBox)
        {
            return;
        }
        string? last = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var text = files.ReadText(files.Status);
                if (text is not null && text != last)
                {
                    last = text;
                    var status = reader.Current();
                    events.Publish(home.AssociationId, EventNames.Box, status);
                    NoticeShutdown(status);
                }
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or ArgumentException)
            {
                logger.LogWarning("box status not read: {Error}", error.Message);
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

    // One note per power-off, in every open incident: the agent's `shutdown.at` is the key.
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
        store.PutMeta(MetaShutdownNoticed, at);
        var percent = Fields.Integer(shutdown, "percent");
        var text = percent is null
            ? "The box's battery is low: the box agent is powering the box off cleanly."
            : $"The box's battery is at {percent} %: the box agent is powering the box off cleanly.";
        var now = clock.Now;
        var written = 0;
        foreach (var incident in store.AllIncidents(home.AssociationId))
        {
            var incidentId = Fields.RequireString(incident, "id");
            if (!StatusChain.IsIncidentOpen(Core.Journal.Entry.From(store.EntriesReferringTo(home.AssociationId, incidentId)), incidentId))
            {
                continue;
            }
            var draft = new JsonObject
            {
                ["incidentId"] = incidentId,
                ["timestamp"] = Timestamps.Wire(now),
                ["clockTrust"] = ClockTrusts.Unknown,
                ["operator"] = Compose.HubOperator,
                ["type"] = EntryTypes.Note,
                ["text"] = text,
            };
            var stored = store.AppendHubEntry(home.AssociationId, draft);
            events.Publish(home.AssociationId, EventNames.Entry, stored);
            written++;
        }
        logger.LogWarning("box agent reports a low battery power-off at {At}; {Count} note(s) written", at, written);
    }
}
