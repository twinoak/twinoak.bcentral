using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Events;

namespace BCentral.Hub.Radio;

// Every radio fact the hub writes reaches /events: each entry as an `entry` event, an unknown
// sender's register entry as a `register` event, and the whole radio state as a `radio` event
// on every change (connection, queue, outbox, contacts). The radio belongs to the home
// association, as the hub's own entries do.
//
// An event is a row of the ring, so publishing one is a write that takes its turn (P5-26). When
// the store stays busy past its wait the event is not published and a line says so; the
// exception stops here. The fact itself is stored already — these handlers run after the
// journal's write — and a client reads it at its next round; the radio's state goes out whole
// with its next change. Let through, the exception would reach the radio's own loops (the
// supervisor's, the outbox's), where a fan-out that failed is not a radio fault.
public sealed class RadioFanout
{
    private readonly EventBus events;
    private readonly HomeAssociation home;
    private readonly ILogger<RadioFanout> logger;

    public RadioFanout(RadioService radio, EventBus events, HomeAssociation home, ILogger<RadioFanout> logger)
    {
        this.events = events;
        this.home = home;
        this.logger = logger;
        radio.EntryWritten += entry => Publish(EventNames.Entry, entry);
        radio.RegisterChanged += entry => Publish(EventNames.Register, entry);
        radio.StateChanged += state => Publish(EventNames.Radio, state);
    }

    private void Publish(string eventName, JsonNode data)
    {
        try
        {
            events.Publish(home.AssociationId, eventName, data);
        }
        catch (StoreBusyException busy)
        {
            logger.LogWarning("the radio's `{Event}` event was not published: {Error}", eventName, busy.Message);
        }
    }
}
