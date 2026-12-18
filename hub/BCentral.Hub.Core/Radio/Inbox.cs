using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.Core.Store;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// What one drain did; `Held` is what the inbox holds after it (P5-30).
public sealed record DrainResult(int Stored, int Duplicates, int Skipped, int Held, bool Completed);

// The inbox (the port of app/src/radio/inbox.svelte.ts, P0-06, text protocol v2): on
// PUSH_CODE_MSG_WAITING and after every connect, the companion's queue is drained with
// CMD_SYNC_NEXT_MESSAGE until it says empty. For each direct message the 6-byte sender prefix is
// matched against the companion's contact list (read again once when it is not there), then the
// register's radios, to the full public key; the key to a register entry (created as "unknown
// <prefix>", origin private, when there is none); and the message_in is stored as received
// (control characters the schema refuses replaced by U+FFFD, P5-02) with
// its dedupe key and the sender's current assignments as its pointIds (P4-14) — a second delivery
// of the same message stores nothing. Nothing in the text is read; no status moves because of an
// incoming message. Channel messages are logged only.
//
// A message_in needs an incident: the open one. While none is open nothing is synced; the
// companion keeps its queue until one is.
//
// A message taken from the companion is kept until it is in the journal (P5-30, open-questions
// 4.47). The companion no longer holds it once CMD_SYNC_NEXT_MESSAGE has returned it, so a write
// the store refuses — StoreBusyException after the gate's wait, or any other store error — does
// not drop it: the inbox holds it in memory, in the order heard, with the time it was received,
// the operation that was open then and the hub's clockTrust then. Held messages are written
// first, before anything newer, so the journal has them in the order the radio heard them and
// with their own receive times. While it holds anything the inbox tries again every
// RetryInterval on the service's clock (RadioService's loop asks), not only when the next message
// arrives; at a stop of the service it tries once more and logs what it still holds. Held
// messages live in the process: a restart or a kill of the hub loses them (the report of P5-30).
public sealed class Inbox
{
    // How long a held message waits for its next try: the store's own wait (P5-26), from the
    // same constant. A store that refused a write had writers ahead for that long, or another
    // process on the file; asking again sooner would queue behind the same writers.
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(SqliteStore.BusyTimeoutSeconds);

    private readonly RadioSupervisor supervisor;
    private readonly RadioJournal journal;
    private readonly ILogger logger;
    private readonly object sync = new();
    private readonly List<HeldMessage> held = [];
    private DateTimeOffset? lastTryAt;

    public Inbox(RadioSupervisor supervisor, RadioJournal journal, ILogger logger)
    {
        this.supervisor = supervisor;
        this.journal = journal;
        this.logger = logger;
    }

    // The number of held messages changed (the radio state counts them).
    public event Action? Changed;

    // Messages heard and not yet in the journal (RadioState.heldMessages).
    public int Held
    {
        get
        {
            lock (sync)
            {
                return held.Count;
            }
        }
    }

    // Whether a held message is due for its next try at `now` (the service's clock).
    public bool RetryDue(DateTimeOffset now)
    {
        lock (sync)
        {
            return held.Count > 0 && (lastTryAt is null || now - lastTryAt.Value >= RetryInterval);
        }
    }

    // Pulls everything waiting on the companion into the journal, after what the inbox holds.
    public async Task<DrainResult> DrainAsync(CancellationToken cancellationToken)
    {
        var before = Held;
        try
        {
            return await DrainCoreAsync(cancellationToken);
        }
        finally
        {
            ChangedSince(before);
        }
    }

    // One try of what the inbox holds, with no message from the companion (RadioService's loop,
    // every RetryInterval while it holds anything). Returns how many went into the journal.
    public int RetryHeld()
    {
        var before = Held;
        var written = WriteHeld(out _);
        ChangedSince(before);
        return written;
    }

    // At a stop of the service: one more try, and what is still held is said — with each text,
    // as the log is then all that is left of it.
    public void StopAndReport()
    {
        RetryHeld();
        List<HeldMessage> left;
        lock (sync)
        {
            left = [.. held];
        }
        if (left.Count == 0)
        {
            return;
        }
        var texts = string.Join("; ", left.Select(item => $"{Timestamps.Wire(item.ReceivedAt)} from {item.Message.PubKeyPrefix}: {item.Message.Text}"));
        logger.LogError("{Count} message(s) the radio heard were not written to the journal before the stop and are lost: {Texts}", left.Count, texts);
    }

    private async Task<DrainResult> DrainCoreAsync(CancellationToken cancellationToken)
    {
        var stored = WriteHeld(out var refused);
        var link = supervisor.Link;
        if (link is null)
        {
            return new DrainResult(stored, 0, 0, Held, false);
        }
        var incident = journal.OpenIncident();
        if (incident is null)
        {
            logger.LogInformation("no open incident; incoming messages stay on the companion until one is");
            return new DrainResult(stored, 0, 0, Held, false);
        }
        var incidentId = Fields.RequireString(incident, "id");
        var duplicates = 0;
        var skipped = 0;
        for (; ; )
        {
            NextMessage next;
            try
            {
                next = await link.NextMessageAsync(null, cancellationToken);
            }
            catch (Exception error) when (error is CompanionException or FrameException)
            {
                logger.LogWarning("sync failed: {Error}", error.Message);
                return new DrainResult(stored, duplicates, skipped, Held, false);
            }
            if (next.Kind == NextMessageKind.Empty)
            {
                return new DrainResult(stored, duplicates, skipped, Held, true);
            }
            if (next.Kind == NextMessageKind.Channel)
            {
                skipped++;
                logger.LogInformation("channel message ({Bytes} bytes) ignored; channels are not in the journal", next.Frame!.Length);
                continue;
            }
            var message = next.Message!;
            // Received now: the hub's clock and clockTrust at the moment the companion gave it
            // up, kept with the message whenever it is written.
            var receivedAt = journal.Now;
            var clockTrust = journal.ClockTrust;
            var publicKey = await ResolveSenderAsync(message.PubKeyPrefix, cancellationToken);
            if (publicKey is null)
            {
                skipped++;
                logger.LogWarning("message from unknown prefix {Prefix} not in the contact list; dropped: {Text}", message.PubKeyPrefix, message.Text);
                continue;
            }
            var item = new HeldMessage(incidentId, message, publicKey, receivedAt, clockTrust);
            if (refused)
            {
                // The store refused a write in this drain already: the message goes behind the
                // held ones untried, so it is never written before them, and the drain does not
                // wait at the gate once more for every message the companion still has.
                Hold(item, null);
                continue;
            }
            switch (Write(item, out var failure))
            {
                case Receipt.Stored:
                    stored++;
                    break;
                case Receipt.Duplicate:
                    duplicates++;
                    break;
                default:
                    Hold(item, failure);
                    refused = failure is StoreBusyException;
                    break;
            }
        }
    }

    // Tries every held message once, oldest first. A busy store ends the pass — the ones behind
    // stay in their order, as the store would refuse them too; another error leaves that one
    // held and goes on, so one message the store will not take does not keep the others out.
    // `refused` says whether the store was busy.
    private int WriteHeld(out bool refused)
    {
        refused = false;
        List<HeldMessage> pass;
        lock (sync)
        {
            if (held.Count == 0)
            {
                return 0;
            }
            pass = [.. held];
        }
        var written = 0;
        foreach (var item in pass)
        {
            var receipt = Write(item, out var failure);
            if (receipt == Receipt.Failed)
            {
                logger.LogWarning("a held message from {Prefix} (heard {At}) is still not in the journal: {Error}", item.Message.PubKeyPrefix, Timestamps.Wire(item.ReceivedAt), failure!.Message);
                if (failure is StoreBusyException)
                {
                    refused = true;
                    break;
                }
                continue;
            }
            lock (sync)
            {
                held.Remove(item);
            }
            if (receipt == Receipt.Stored)
            {
                written++;
            }
        }
        lock (sync)
        {
            // From the end of the pass: a try that waited out the gate is not due again at once.
            lastTryAt = journal.Now;
        }
        if (written > 0)
        {
            logger.LogInformation("{Count} held message(s) written to the journal; {Held} still held", written, Held);
        }
        return written;
    }

    private void Hold(HeldMessage item, Exception? failure)
    {
        int count;
        lock (sync)
        {
            held.Add(item);
            lastTryAt = journal.Now;
            count = held.Count;
        }
        logger.LogError(
            "storing a message from {Prefix} failed: {Error}; held in memory ({Count} held) and tried again every {Seconds} s; text {Text}",
            item.Message.PubKeyPrefix,
            failure?.Message ?? "the store refused an earlier one in this drain",
            count,
            RetryInterval.TotalSeconds,
            item.Message.Text);
    }

    private void ChangedSince(int before)
    {
        if (Held != before)
        {
            Changed?.Invoke();
        }
    }

    private enum Receipt
    {
        Stored,
        Duplicate,
        Failed,
    }

    // One message into the journal: the sender's register entry (created for an unknown key), the
    // dedupe check, the message_in under the time it was received. Failed, with the error, when
    // the store refused any of it; nothing of the message_in is then stored.
    private Receipt Write(HeldMessage item, out Exception? failure)
    {
        failure = null;
        var message = item.Message;
        JsonObject stored;
        string label;
        IReadOnlyList<string> pointIds;
        try
        {
            var counterparty = RegisterEntryFor(item.PublicKey, message.PubKeyPrefix);
            var counterpartyId = Fields.RequireString(counterparty, "id");
            label = Fields.RequireString(counterparty, "label");
            var key = Compose.DedupeKey(item.PublicKey, message.SenderTimestamp, message.Text);
            if (journal.EntryByDedupeKey(key) is { } existing)
            {
                logger.LogInformation("duplicate of {Existing} from \"{Label}\"; not stored again", Fields.RequireString(existing, "id"), label);
                return Receipt.Duplicate;
            }
            // The tagging rule (P4-14; sync-protocol.md, the single-writer table): the sender's
            // assignments at arrival, read off the journal, never guessed.
            pointIds = journal.AssignmentsOf(counterpartyId, item.ReceivedAt);
            // The journal's texts carry no control characters but tab, line feed and carriage
            // return (the schema's multiLine); a radio does not ask the schema, so the others are
            // replaced, one for one, and the message is never dropped for them (text-protocol.md,
            // "Incoming"). The dedupe key above is over the text as the radio delivered it.
            stored = journal.Write(Compose.MessageIn(item.IncidentId, item.ReceivedAt, item.ClockTrust, counterpartyId, Texts.WithoutControlCharacters(message.Text), key, pointIds));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            failure = error;
            return Receipt.Failed;
        }
        // In the journal from here on. The announcement (the `entry` event) is a write of its own
        // that may be refused in turn; that does not make the message unwritten (P5-30).
        try
        {
            journal.Announce(stored);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("message_in {Id} is in the journal; announcing it failed: {Error}", Fields.RequireString(stored, "id"), error.Message);
        }
        logger.LogInformation("message_in {Id} from \"{Label}\": {Text}{Snr}{Points}", Fields.RequireString(stored, "id"), label, message.Text, message.Snr is null ? "" : $" (SNR {message.Snr} dB)", pointIds.Count == 0 ? "" : $" [points {string.Join(", ", pointIds)}]");
        return Receipt.Stored;
    }

    // A message taken from the companion and not yet in the journal.
    private sealed record HeldMessage(string IncidentId, ContactMessage Message, string PublicKey, DateTimeOffset ReceivedAt, string ClockTrust);

    // The sender's full public key for a 6-byte prefix: the companion's contact list first,
    // then the list read again (the message may be from a contact added since connect), then the
    // register's radios. Null when none has exactly one key with that prefix.
    private async Task<string?> ResolveSenderAsync(string prefix, CancellationToken cancellationToken)
    {
        var known = FindByKeyPrefix(supervisor.State.Contacts.Select(contact => contact.PublicKey), prefix);
        if (known is not null)
        {
            return known;
        }
        try
        {
            var refreshed = FindByKeyPrefix((await supervisor.RefreshContactsAsync(cancellationToken)).Select(contact => contact.PublicKey), prefix);
            if (refreshed is not null)
            {
                return refreshed;
            }
        }
        catch (Exception error) when (error is CompanionException or FrameException)
        {
            logger.LogWarning("contact list refresh failed: {Error}", error.Message);
        }
        return FindByKeyPrefix(journal.KeyedRegisterEntries().Select(entry => Fields.RequireString(entry, "publicKey")), prefix);
    }

    // Exact, case-sensitive prefix match over the lowercase hex keys. One hit is the sender;
    // none or more than one is "unknown" (no guessing).
    public static string? FindByKeyPrefix(IEnumerable<string> keys, string prefix)
    {
        var hits = keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    // The register entry for a public key, created when there is none (P0-06).
    private JsonObject RegisterEntryFor(string publicKey, string prefix)
    {
        var existing = journal.RegisterEntryByPublicKey(publicKey);
        if (existing is not null)
        {
            return existing;
        }
        var created = journal.CreateRegisterEntry(Compose.UnknownRegisterEntry(publicKey, prefix, journal.Now, journal.HubId));
        logger.LogInformation("new register entry \"{Label}\" for {Key}…", Fields.RequireString(created, "label"), publicKey[..12]);
        return created;
    }
}
