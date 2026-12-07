using BCentral.Hub.Auth;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Events;

namespace BCentral.Hub.Radio;

// Every radio fact the hub writes reaches /events: each entry as an `entry` event, an unknown
// sender's register entry as a `register` event, and the whole radio state as a `radio` event
// on every change (connection, queue, outbox, contacts). The radio belongs to the home
// association, as the hub's own entries do.
public sealed class RadioFanout
{
    public RadioFanout(RadioService radio, EventBus events, HomeAssociation home)
    {
        radio.EntryWritten += entry => events.Publish(home.AssociationId, EventNames.Entry, entry);
        radio.RegisterChanged += entry => events.Publish(home.AssociationId, EventNames.Register, entry);
        radio.StateChanged += state => events.Publish(home.AssociationId, EventNames.Radio, state);
    }
}
