using System.Text.Json.Nodes;
using BCentral.Hub.Core.Derive;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.Core.Store;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// POST /radio/send as the hub reads it: the body's fields, validated by the HTTP layer against
// the contract's SendRequest.
public sealed record SendRequest(string IncidentId, string CounterpartyId, string Text, string Operator, string? RefersTo, IReadOnlyList<string>? PointIds);

public sealed record SendAllRequest(string IncidentId, IReadOnlyList<string> CounterpartyIds, string Text, string Operator, IReadOnlyList<string>? PointIds);

// The hub's radio logic as the single writer of every radio fact (P4-05): the compose rules, the
// companion's contact table, the outbox, the inbox and the send queue over one supervisor, and
// the operations behind /radio/*. Every request that writes goes through one lock, so two
// operators' sends are accepted in the order they arrived and get consecutive deviceSeq values
// (sync-protocol.md, "Two clients send to the same recipient at the same second"). The
// background work — the contact sync on connect and on a register change, the drain on
// PUSH_CODE_MSG_WAITING and after connect, the contact list read again on PUSH_CODE_NEW_ADVERT —
// runs in ExecuteAsync; on start a transmission the last run left at `sent` is closed (P5-04); the queue's loop is started
// here and stopped with the service. Without a radio configured the service does nothing and
// every operation says so (503 no_radio_here).
public sealed class RadioService : BackgroundService
{
    private readonly RadioSupervisor supervisor;
    private readonly RadioOptions options;
    private readonly ILogger logger;
    private readonly SemaphoreSlim writer = new(1, 1);
    private readonly SemaphoreSlim work = new(0);
    private readonly object gate = new();
    private bool syncRequested;
    private bool drainRequested;
    private bool rereadRequested;

    public RadioService(RadioSupervisor supervisor, SqliteStore store, string associationId, RadioOptions options, TimeProvider time, HostClock hostClock, ILogger logger)
        : this(supervisor, store, () => associationId, options, time, hostClock, logger)
    {
    }

    public RadioService(RadioSupervisor supervisor, SqliteStore store, Func<string> association, RadioOptions options, TimeProvider time, HostClock hostClock, ILogger logger)
    {
        this.supervisor = supervisor;
        this.options = options;
        this.logger = logger;
        Journal = new RadioJournal(store, association, time, hostClock);
        Contacts = new CompanionContacts(supervisor, Journal, options, logger);
        Outbox = new Outbox(Journal, options, supervisor.CompanionClockAsync, logger);
        Queue = new SendQueue(options, time, RadioReady, TransmitAsync, logger);
        Inbox = new Inbox(supervisor, Journal, logger);
        Journal.EntryWritten += entry => EntryWritten?.Invoke(entry);
        Journal.RegisterChanged += entry => RegisterChanged?.Invoke(entry);
        supervisor.Changed += _ => PublishState();
        supervisor.Connected += OnConnected;
        supervisor.Pushed += OnPush;
        Queue.Changed += PublishState;
        Outbox.Changed += PublishState;
        Contacts.Changed += PublishState;
        Inbox.Changed += PublishState;
    }

    public RadioJournal Journal { get; }
    public CompanionContacts Contacts { get; }
    public Outbox Outbox { get; }
    public SendQueue Queue { get; }
    public Inbox Inbox { get; }

    public bool HasRadio => supervisor.HasRadio;

    // Every entry the hub writes as a radio fact, as stored (the HTTP layer's `entry` event).
    public event Action<JsonObject>? EntryWritten;

    // A register entry the hub wrote (an unknown sender's), as stored (the `register` event).
    public event Action<JsonObject>? RegisterChanged;

    // The whole radio state after every change (the `radio` event).
    public event Action<JsonObject>? StateChanged;

    // --- the background work ----------------------------------------------------------------

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!HasRadio)
        {
            return;
        }
        try
        {
            await RestoreFromStoreAsync(stoppingToken);
            Queue.Start();
            while (!stoppingToken.IsCancellationRequested)
            {
                // Woken by work, or by the tick while the inbox holds messages the store refused
                // (P5-30): their next try is due every Inbox.RetryInterval on the service's clock,
                // with or without a new message.
                if (!await work.WaitAsync(options.Tick, stoppingToken))
                {
                    RetryHeldWhenDue(stoppingToken);
                    continue;
                }
                bool sync;
                bool drain;
                bool reread;
                lock (gate)
                {
                    sync = syncRequested;
                    drain = drainRequested;
                    reread = rereadRequested;
                    syncRequested = false;
                    drainRequested = false;
                    rereadRequested = false;
                }
                // One piece of background work that fails must not end the service — the queue
                // stops with it, and every later send would wait for ever behind a radio that
                // reads `connected` (P5-04). It is logged and the loop goes on; the work is asked
                // for again by the next connect, register change or push.
                try
                {
                    if (sync || reread)
                    {
                        await Contacts.SyncAsync(stoppingToken, reread);
                    }
                    if (drain)
                    {
                        await Inbox.DrainAsync(stoppingToken);
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(error, "radio background work failed (contact sync {Sync}, reread {Reread}, drain {Drain}); the service goes on", sync, reread, drain);
                }
                RetryHeldWhenDue(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
        finally
        {
            await Queue.StopAsync();
            // What the radio heard and the store refused gets one more try; what is still held is
            // logged with its text (P5-30).
            try
            {
                Inbox.StopAndReport();
            }
            catch (Exception error)
            {
                logger.LogError(error, "the inbox's last try at the stop failed");
            }
        }
    }

    private void RetryHeldWhenDue(CancellationToken stoppingToken)
    {
        if (!Inbox.RetryDue(Journal.Now))
        {
            return;
        }
        try
        {
            Inbox.RetryHeld();
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(error, "retrying the inbox's held messages failed; the service goes on");
        }
    }

    // What the service does first on start: closes what the last run left on the air and queues
    // the pending messages again. Under the writer's lock, as every request that writes is — the
    // server takes requests while this runs, and a send accepted in the first moments has already
    // stored and queued its message: read outside the lock, that message was found pending in the
    // store, queued a second time, refused (already_queued), and the refusal ended the service
    // before the queue had started — every later send waited for ever behind a radio that read
    // `connected` (P5-04, seen in one test run in fifteen). A send is now wholly before this
    // (its message is held by the queue and skipped) or wholly after. A failure here is logged
    // and the queue starts regardless: what was not restored is visible with Retry.
    public async Task RestoreFromStoreAsync(CancellationToken cancellationToken)
    {
        await writer.WaitAsync(cancellationToken);
        try
        {
            CloseInterrupted();
            RequeuePending();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "the radio's messages were not restored from the store; the queue starts without them");
        }
        finally
        {
            writer.Release();
        }
    }

    // A message the last run left at `sent` with no end (P5-04). A clean stop closes its own
    // transmission (Outbox); what is found here was cut by a power loss or a kill. The ack window
    // is 20 s at most and no receipt can be matched after a restart — the expected ack code died
    // with the process — so the window has closed for the hub whatever the clock says: the
    // message is given up, by the hub, with the same words, and stays visible with Retry. It is
    // not queued again by itself: the radio may well have delivered it, and a second transmission
    // nobody asked for would be a duplicate on the recipient's screen.
    private void CloseInterrupted()
    {
        var interrupted = Journal.InterruptedMeshMessages();
        foreach (var message in interrupted)
        {
            Journal.RecordStatus(message, Statuses.GivenUp, Compose.HubOperator, Compose.Texts.HubStopped);
        }
        if (interrupted.Count > 0)
        {
            logger.LogWarning("{Count} message(s) were on the air when the hub last stopped: given up", interrupted.Count);
        }
    }

    // The pending mesh messages of the open incidents, queued again under their own batchId
    // (restored); their runs carry the operator `hub`, no request having caused them.
    private void RequeuePending()
    {
        // Not what the queue already holds: a send accepted before this ran.
        var pending = Journal.PendingMeshMessages().Where(message => !Queue.Holds(message.Id)).ToList();
        if (pending.Count == 0)
        {
            return;
        }
        Queue.Enqueue(pending.Select(message => (message, Compose.HubOperator)).ToList(), restored: true);
        logger.LogInformation("{Count} pending message(s) queued again from the store", pending.Count);
    }

    private void OnConnected()
    {
        lock (gate)
        {
            syncRequested = true;
            drainRequested = true;
        }
        work.Release();
        Queue.Resume();
    }

    private void OnPush(byte[] frame)
    {
        if (frame.Length == 0 || frame[0] is not (Push.MsgWaiting or Push.NewAdvert))
        {
            return;
        }
        lock (gate)
        {
            if (frame[0] == Push.MsgWaiting)
            {
                drainRequested = true;
            }
            else
            {
                // The companion heard an advert and its table may have changed under the hub
                // (P5-04): the list is read again and the register's radios get their slots.
                rereadRequested = true;
            }
        }
        work.Release();
    }

    // The register changed (an envelope pushed a register entry): the companion's table follows.
    public void RegisterChangedExternally()
    {
        if (!HasRadio)
        {
            return;
        }
        lock (gate)
        {
            syncRequested = true;
        }
        work.Release();
    }

    private bool RadioReady()
    {
        return supervisor.State.IsConnected;
    }

    private void PublishState()
    {
        StateChanged?.Invoke(State());
    }

    // --- the state --------------------------------------------------------------------------

    public JsonObject State()
    {
        return RadioStateJson.State(supervisor.State, options, Contacts.Loaded, Queue.Snapshot, Outbox.Active, Inbox.Held);
    }

    public JsonObject QueueState()
    {
        return RadioStateJson.Queue(Queue.Snapshot, Outbox.Active, options);
    }

    // The companion's contact list as it holds it, each row with the register entry bound to
    // its key when there is one.
    public JsonArray ContactsJson()
    {
        var rows = supervisor.State.Contacts.Select(contact => (JsonNode)RadioStateJson.Contact(contact, Contacts.RegisterEntryIdFor(contact.PublicKey)));
        return new JsonArray(rows.ToArray());
    }

    // --- the operations ---------------------------------------------------------------------

    private void RequireRadio()
    {
        if (!HasRadio)
        {
            throw new RadioRefusedException(503, RadioErrorCodes.NoRadioHere, "This hub has no radio.");
        }
    }

    // One radio message: the hub creates the message_out (the drill prefix, the 160-byte rule),
    // makes sure the companion knows the recipient when it is connected, queues the message and
    // returns the entry. A disconnected companion does not refuse the send: the queue pauses.
    public async Task<JsonObject> SendAsync(SendRequest request, CancellationToken cancellationToken)
    {
        RequireRadio();
        await writer.WaitAsync(cancellationToken);
        try
        {
            var drill = CheckIncident(request.IncidentId);
            var recipient = CheckRecipient(request.CounterpartyId);
            var text = Compose.Text(request.Text, drill);
            if (request.RefersTo is not null)
            {
                var target = Journal.EntryById(request.RefersTo) ?? throw new RadioRefusedException(404, RadioErrorCodes.NotFound, "No such id in this association.");
                if (target.Type != EntryTypes.MessageIn)
                {
                    throw new RadioRefusedException(400, RadioErrorCodes.InvalidBody, "refersTo must be a message_in.", new JsonObject { ["pointer"] = "/refersTo" });
                }
            }
            CheckPoints(request.IncidentId, request.PointIds);
            await EnsureLoadedIfConnectedAsync(recipient, cancellationToken);
            var message = Journal.Append(Compose.MessageOut(request.IncidentId, Journal.Now, Journal.ClockTrust, request.Operator, request.CounterpartyId, text, null, request.RefersTo, request.PointIds));
            Queue.Enqueue([(message, request.Operator)]);
            return message.Json;
        }
        finally
        {
            writer.Release();
        }
    }

    // One text to many: one message_out per recipient, the same new batchId on every one, queued
    // in the given order. The whole batch is refused when the text is too long, a recipient has
    // no radio, or (connected) a recipient cannot be loaded: nothing is created.
    public async Task<(string BatchId, IReadOnlyList<JsonObject> Messages)> SendAllAsync(SendAllRequest request, CancellationToken cancellationToken)
    {
        RequireRadio();
        await writer.WaitAsync(cancellationToken);
        try
        {
            if (request.CounterpartyIds.Count == 0)
            {
                throw new RadioRefusedException(400, RadioErrorCodes.NoRecipients, "No recipients.");
            }
            if (request.CounterpartyIds.Distinct(StringComparer.Ordinal).Count() != request.CounterpartyIds.Count)
            {
                throw new RadioRefusedException(400, RadioErrorCodes.InvalidBody, "A recipient is listed twice.", new JsonObject { ["pointer"] = "/counterpartyIds" });
            }
            var drill = CheckIncident(request.IncidentId);
            var text = Compose.Text(request.Text, drill);
            CheckPoints(request.IncidentId, request.PointIds);
            var recipients = new List<JsonObject>();
            foreach (var counterpartyId in request.CounterpartyIds)
            {
                recipients.Add(CheckRecipient(counterpartyId));
            }
            foreach (var recipient in recipients)
            {
                await EnsureLoadedIfConnectedAsync(recipient, cancellationToken);
            }
            var batchId = Ulids.New();
            var messages = new List<(Entry Message, string Operator)>();
            foreach (var recipient in recipients)
            {
                var counterpartyId = Fields.RequireString(recipient, "id");
                messages.Add((Journal.Append(Compose.MessageOut(request.IncidentId, Journal.Now, Journal.ClockTrust, request.Operator, counterpartyId, text, batchId, null, request.PointIds)), request.Operator));
            }
            Queue.Enqueue(messages);
            return (batchId, messages.Select(pair => pair.Message.Json).ToList());
        }
        finally
        {
            writer.Release();
        }
    }

    // A given-up or never-sent message goes to the end of the queue under its own batchId.
    public async Task<JsonObject> RetryAsync(string messageId, string operatorName, CancellationToken cancellationToken)
    {
        RequireRadio();
        await writer.WaitAsync(cancellationToken);
        try
        {
            var message = MeshMessage(messageId);
            var status = Journal.StatusOf(message);
            if (status is not (Statuses.Pending or Statuses.GivenUp))
            {
                throw new RadioRefusedException(409, RadioErrorCodes.WrongStatus, $"The message is {status}; only a pending or given-up message can be queued again.");
            }
            if (Queue.Holds(messageId) || Outbox.Active?.MessageId == messageId)
            {
                throw new RadioRefusedException(409, RadioErrorCodes.AlreadyQueued, "The queue already holds this message.");
            }
            Queue.Enqueue([(message, operatorName)]);
            return QueueState();
        }
        finally
        {
            writer.Release();
        }
    }

    // P3-08's cancel: a message waiting its turn, or preparing, leaves the queue and nothing is
    // written; one that is transmitting cannot be taken back.
    public async Task<JsonObject> CancelAsync(string messageId, CancellationToken cancellationToken)
    {
        RequireRadio();
        await writer.WaitAsync(cancellationToken);
        try
        {
            MeshMessage(messageId);
            if (!TakeBack(messageId))
            {
                throw new RadioRefusedException(409, RadioErrorCodes.NotQueued, "The queue does not hold this message.");
            }
            return QueueState();
        }
        finally
        {
            writer.Release();
        }
    }

    // The one manual status (text-protocol.md): cancelled in the queue if it waits there, then
    // given_up with the operator's reason, written by the hub.
    public async Task<JsonObject> GiveUpAsync(string messageId, string text, string operatorName, CancellationToken cancellationToken)
    {
        RequireRadio();
        await writer.WaitAsync(cancellationToken);
        try
        {
            var message = MeshMessage(messageId);
            if (Journal.StatusOf(message) == Statuses.Delivered)
            {
                throw new RadioRefusedException(409, RadioErrorCodes.DeliveredIsFinal, "The message is delivered; delivered is final.");
            }
            var reason = text.Trim();
            if (reason.Length == 0)
            {
                throw new RadioRefusedException(400, RadioErrorCodes.InvalidBody, "A reason is required.", new JsonObject { ["pointer"] = "/text" });
            }
            TakeBack(messageId);
            return Journal.RecordStatus(message, Statuses.GivenUp, operatorName, reason).Json;
        }
        finally
        {
            writer.Release();
        }
    }

    // Out of the queue (waiting) or the outbox (preparing); throws transmitting once the radio
    // has the payload. False when nobody held it.
    private bool TakeBack(string messageId)
    {
        if (Outbox.IsTransmitting(messageId))
        {
            throw new RadioRefusedException(409, RadioErrorCodes.Transmitting, "The radio is transmitting this message; wait for the receipt or the give-up.");
        }
        var fromQueue = Queue.Cancel(messageId);
        var fromOutbox = Outbox.Cancel(messageId);
        return fromQueue || fromOutbox;
    }

    // The message must be a mesh message_out of this association: 404 when unknown, 409
    // wrong_status when it has no chain.
    private Entry MeshMessage(string messageId)
    {
        var message = Journal.EntryById(messageId) ?? throw new RadioRefusedException(404, RadioErrorCodes.NotFound, "No such id in this association.");
        if (!StatusChain.HasStatusChain(message))
        {
            throw new RadioRefusedException(409, RadioErrorCodes.WrongStatus, "Only a mesh message_out has a status chain.");
        }
        return message;
    }

    // The incident must exist and be open; returns its drill flag.
    private bool CheckIncident(string incidentId)
    {
        var incident = Journal.Incident(incidentId) ?? throw new RadioRefusedException(404, RadioErrorCodes.NotFound, "No such id in this association.");
        if (!Journal.IsIncidentOpen(incidentId))
        {
            throw new RadioRefusedException(409, RadioErrorCodes.IncidentClosed, "The incident is closed.");
        }
        return Fields.Boolean(incident, "drill") ?? false;
    }

    // Every id a message is tagged with must be a point of the message's own incident (P5-02): a
    // tag on anything else — a note, another incident's point, an id nobody holds — would show
    // the message under a point that is not there. The hub writes the message, so the hub is
    // where this is known; an entry a client pushes is not judged this way (the union merge
    // takes entries in any order, and a point may arrive after the entry that names it).
    private void CheckPoints(string incidentId, IReadOnlyList<string>? pointIds)
    {
        foreach (var pointId in pointIds ?? [])
        {
            var point = Journal.EntryById(pointId);
            if (point is null || point.Type != EntryTypes.Point || point.IncidentId != incidentId)
            {
                throw new RadioRefusedException(400, RadioErrorCodes.InvalidBody, "pointIds must name points of this incident.", new JsonObject { ["pointer"] = "/pointIds" });
            }
        }
    }

    // The recipient must be a register entry with a radio.
    private JsonObject CheckRecipient(string counterpartyId)
    {
        var recipient = Journal.RegisterEntry(counterpartyId) ?? throw new RadioRefusedException(404, RadioErrorCodes.NotFound, "No such id in this association.");
        if (Fields.String(recipient, "publicKey") is null)
        {
            throw new RadioRefusedException(409, RadioErrorCodes.RecipientHasNoRadio, "The register entry has no public key.", new JsonObject { ["counterpartyId"] = counterpartyId });
        }
        return recipient;
    }

    // Connected: the recipient's key must be in the companion's table before the message is
    // accepted. Disconnected: the outbox loads it at transmission time.
    private async Task EnsureLoadedIfConnectedAsync(JsonObject recipient, CancellationToken cancellationToken)
    {
        var link = supervisor.Link;
        if (link is null)
        {
            return;
        }
        try
        {
            await Contacts.EnsureLoadedAsync(recipient, link, cancellationToken);
        }
        catch (ContactNotLoadableException error)
        {
            throw new RadioRefusedException(409, RadioErrorCodes.ContactNotLoadable, error.Message, new JsonObject { ["counterpartyId"] = error.RegisterEntryId });
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            // The link failed under the check: the queue pauses and the outbox loads the contact
            // when the radio is back.
            logger.LogWarning("contact check before the send failed: {Error}", error.Message);
        }
    }

    // --- the queue's transmission -----------------------------------------------------------

    // One message handed over by the queue. Returns what was refused (nothing written), or null.
    private async Task<string?> TransmitAsync(QueueItem item, CancellationToken cancellationToken)
    {
        var message = Journal.EntryById(item.MessageId);
        if (message is null || !StatusChain.HasStatusChain(message))
        {
            return "not a mesh message of this journal";
        }
        var status = Journal.StatusOf(message);
        if (status is not (Statuses.Pending or Statuses.GivenUp))
        {
            // The status moved while the message waited its turn (a give-up by hand).
            return $"the message is {status}";
        }
        var recipient = Journal.RegisterEntry(message.CounterpartyId!);
        var key = recipient is null ? null : Fields.String(recipient, "publicKey");
        if (recipient is null || key is null)
        {
            return Compose.Texts.RecipientHasNoRadio;
        }
        var link = supervisor.Link;
        if (link is null)
        {
            // The link dropped between the queue's check and here (P0-05: a failure before a
            // receipt is given_up with its reason, visible with Retry).
            Journal.RecordStatus(message, Statuses.GivenUp, item.Operator, Compose.Texts.NoRadio);
            return null;
        }
        try
        {
            await Contacts.EnsureLoadedAsync(recipient, link, cancellationToken);
        }
        catch (ContactNotLoadableException)
        {
            Journal.RecordStatus(message, Statuses.GivenUp, item.Operator, Compose.Texts.ContactNotLoadable);
            return null;
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            Journal.RecordStatus(message, Statuses.GivenUp, item.Operator, Compose.Texts.SendFailed(error.Message));
            return null;
        }
        var outcome = await Outbox.TransmitAsync(message, key, item.Operator, link, cancellationToken);
        logger.LogInformation("{Message} -> {Outcome}", message.Id, outcome);
        return null;
    }
}
