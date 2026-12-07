using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// What one drain did.
public sealed record DrainResult(int Stored, int Duplicates, int Skipped, bool Completed);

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
public sealed class Inbox
{
    private readonly RadioSupervisor supervisor;
    private readonly RadioJournal journal;
    private readonly ILogger logger;

    public Inbox(RadioSupervisor supervisor, RadioJournal journal, ILogger logger)
    {
        this.supervisor = supervisor;
        this.journal = journal;
        this.logger = logger;
    }

    // Pulls everything waiting on the companion into the journal.
    public async Task<DrainResult> DrainAsync(CancellationToken cancellationToken)
    {
        var link = supervisor.Link;
        if (link is null)
        {
            return new DrainResult(0, 0, 0, false);
        }
        var incident = journal.OpenIncident();
        if (incident is null)
        {
            logger.LogInformation("no open incident; incoming messages stay on the companion until one is");
            return new DrainResult(0, 0, 0, false);
        }
        var incidentId = Fields.RequireString(incident, "id");
        var stored = 0;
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
                return new DrainResult(stored, duplicates, skipped, false);
            }
            if (next.Kind == NextMessageKind.Empty)
            {
                return new DrainResult(stored, duplicates, skipped, true);
            }
            if (next.Kind == NextMessageKind.Channel)
            {
                skipped++;
                logger.LogInformation("channel message ({Bytes} bytes) ignored; channels are not in the journal", next.Frame!.Length);
                continue;
            }
            var message = next.Message!;
            try
            {
                switch (await ReceiveAsync(incidentId, message, cancellationToken))
                {
                    case Receipt.Stored:
                        stored++;
                        break;
                    case Receipt.Duplicate:
                        duplicates++;
                        break;
                    default:
                        skipped++;
                        break;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // The message is already out of the companion's queue; the log is all that is
                // left of it. Stopping here would lose the ones behind it as well, so carry on.
                skipped++;
                logger.LogError("storing a message from {Prefix} failed: {Error}; text {Text}", message.PubKeyPrefix, error.Message, message.Text);
            }
        }
    }

    private enum Receipt
    {
        Stored,
        Duplicate,
        Skipped,
    }

    private async Task<Receipt> ReceiveAsync(string incidentId, ContactMessage message, CancellationToken cancellationToken)
    {
        var publicKey = await ResolveSenderAsync(message.PubKeyPrefix, cancellationToken);
        if (publicKey is null)
        {
            logger.LogWarning("message from unknown prefix {Prefix} not in the contact list; dropped: {Text}", message.PubKeyPrefix, message.Text);
            return Receipt.Skipped;
        }
        var counterparty = RegisterEntryFor(publicKey, message.PubKeyPrefix);
        var counterpartyId = Fields.RequireString(counterparty, "id");
        var label = Fields.RequireString(counterparty, "label");
        var key = Compose.DedupeKey(publicKey, message.SenderTimestamp, message.Text);
        if (journal.EntryByDedupeKey(key) is { } existing)
        {
            logger.LogInformation("duplicate of {Existing} from \"{Label}\"; not stored again", Fields.RequireString(existing, "id"), label);
            return Receipt.Duplicate;
        }
        // The tagging rule (P4-14; sync-protocol.md, the single-writer table): the sender's current
        // assignments at arrival, read off the journal, never guessed.
        var now = journal.Now;
        var pointIds = journal.AssignmentsOf(counterpartyId, now);
        // The journal's texts carry no control characters but tab, line feed and carriage return
        // (the schema's multiLine); a radio does not ask the schema, so the others are replaced,
        // one for one, and the message is never dropped for them (text-protocol.md, "Incoming").
        // The dedupe key above is over the text as the radio delivered it.
        var stored = journal.Append(Compose.MessageIn(incidentId, now, journal.ClockTrust, counterpartyId, Texts.WithoutControlCharacters(message.Text), key, pointIds));
        logger.LogInformation("message_in {Id} from \"{Label}\": {Text}{Snr}{Points}", stored.Id, label, message.Text, message.Snr is null ? "" : $" (SNR {message.Snr} dB)", pointIds.Count == 0 ? "" : $" [points {string.Join(", ", pointIds)}]");
        return Receipt.Stored;
    }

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
