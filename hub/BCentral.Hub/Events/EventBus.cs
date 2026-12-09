using System.Text.Json.Nodes;
using System.Threading.Channels;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Events;

public static class EventNames
{
    public const string Entry = "entry";
    public const string Incident = "incident";
    public const string Register = "register";
    public const string Device = "device";
    public const string Radio = "radio";
    public const string Peer = "peer";
    public const string Box = "box";
    public const string Heartbeat = "heartbeat";
    public const string Reset = "reset";
}

// Every change in the hub goes through Publish: it takes the next hub-wide sequence, lands in the
// ring (SQLite, bounded) and reaches every open stream of the tenant in order. Streams subscribe
// per device; a device's fourth stream closes its oldest; a revocation closes them all.
public sealed class EventBus
{
    private readonly SqliteStore store;
    private readonly TimeProvider clock;
    private readonly int ring;
    private readonly List<Subscription> subscriptions = [];
    private readonly object gate = new();

    public EventBus(SqliteStore store, TimeProvider clock, HubOptions options)
    {
        this.store = store;
        this.clock = clock;
        ring = options.EventRing;
    }

    public long Publish(string associationId, string eventName, JsonNode data)
    {
        lock (gate)
        {
            var at = clock.GetUtcNow();
            var seq = store.AppendEvent(associationId, eventName, data, at, ring);
            var row = new EventRow(seq, eventName, Timestamps.Wire(at), Fields.Serialize(data));
            foreach (var subscription in subscriptions)
            {
                if (subscription.AssociationId == associationId)
                {
                    subscription.Channel.Writer.TryWrite(row);
                }
            }
            return seq;
        }
    }

    public Subscription Subscribe(string associationId, string deviceId)
    {
        lock (gate)
        {
            var mine = subscriptions.Where(s => s.AssociationId == associationId && s.DeviceId == deviceId).OrderBy(s => s.Opened).ToList();
            while (mine.Count >= Limits.StreamsPerDevice)
            {
                var oldest = mine[0];
                mine.RemoveAt(0);
                oldest.Close();
                subscriptions.Remove(oldest);
            }
            var subscription = new Subscription(associationId, deviceId, clock.GetUtcNow());
            subscriptions.Add(subscription);
            return subscription;
        }
    }

    public void Unsubscribe(Subscription subscription)
    {
        lock (gate)
        {
            subscriptions.Remove(subscription);
        }
        subscription.Close();
    }

    // A revoked device's streams are closed at once.
    public void CloseStreamsOf(string associationId, string deviceId)
    {
        List<Subscription> closing;
        lock (gate)
        {
            closing = subscriptions.Where(s => s.AssociationId == associationId && s.DeviceId == deviceId).ToList();
            foreach (var subscription in closing)
            {
                subscriptions.Remove(subscription);
            }
        }
        foreach (var subscription in closing)
        {
            subscription.Close();
        }
    }

    // Every stream of an association closes (P5-15: the box took another id; a client that
    // reconnects runs a round and reads the hub again under the new one).
    public void CloseStreamsOf(string associationId)
    {
        List<Subscription> closing;
        lock (gate)
        {
            closing = subscriptions.Where(s => s.AssociationId == associationId).ToList();
            foreach (var subscription in closing)
            {
                subscriptions.Remove(subscription);
            }
        }
        foreach (var subscription in closing)
        {
            subscription.Close();
        }
    }

    public int OpenStreams(string associationId, string deviceId)
    {
        lock (gate)
        {
            return subscriptions.Count(s => s.AssociationId == associationId && s.DeviceId == deviceId);
        }
    }

    public sealed class Subscription
    {
        private readonly CancellationTokenSource closed = new();

        internal Subscription(string associationId, string deviceId, DateTimeOffset opened)
        {
            AssociationId = associationId;
            DeviceId = deviceId;
            Opened = opened;
            Channel = System.Threading.Channels.Channel.CreateUnbounded<EventRow>(new UnboundedChannelOptions { SingleReader = true });
        }

        public string AssociationId { get; }
        public string DeviceId { get; }
        public DateTimeOffset Opened { get; }
        public Channel<EventRow> Channel { get; }
        public CancellationToken Closed => closed.Token;

        internal void Close()
        {
            if (!closed.IsCancellationRequested)
            {
                closed.Cancel();
            }
            Channel.Writer.TryComplete();
        }
    }
}
