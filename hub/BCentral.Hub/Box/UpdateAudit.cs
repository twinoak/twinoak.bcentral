using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Box;

// A box's own update in the audit log (P5-19; docs/open-questions.md 4.16). The agent keeps one
// record per update — its id, the tag, from and to version, the admin's device as this hub named
// it in the request, and `started`, then `committed` or `rolled_back` with the reason's code —
// on /data, where both slots find it, and publishes it as update-record.json. From that record
// the hub writes `box_update_started`, then `box_update_committed` or `box_update_rolled_back`,
// each once per record id: what has been written for an id is a meta row of the store, which is
// on /data too. Whichever hub is running when the record shows a state writes its row, so the
// row that ends an update is written by the slot that came up — the new one when the trial was
// kept, the old one when it was not. No journal entry is written: the journal is the staff's
// communication.
public static partial class UpdateAudit
{
    private const string MetaPrefix = "box.updateAudit.";
    private const string Started = "started";
    private const string Committed = "committed";
    private const string RolledBack = "rolled_back";

    // A version as a release tag carries it (the contract's UpdateTag without its `v`).
    [GeneratedRegex(@"^(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})(-[0-9A-Za-z]+(\.[0-9A-Za-z]+){0,7})?\z")]
    private static partial Regex VersionPattern();

    // A reason code as the contract's UpdateReasonCode spells one.
    [GeneratedRegex(@"^[a-z][a-z0-9_]{2,40}\z")]
    private static partial Regex CodePattern();

    // The contract's Bssid: an access point's address as the agent's scan reports it.
    [GeneratedRegex(@"^[0-9a-f]{2}(:[0-9a-f]{2}){5}\z")]
    private static partial Regex BssidPattern();

    public static bool IsBssid(string value)
    {
        return BssidPattern().IsMatch(value);
    }

    public static string MetaKey(string recordId)
    {
        return MetaPrefix + recordId;
    }

    // "from 1.4.0 to 1.5.0"; a version the record does not carry as one is a question mark —
    // the agent is trusted with the box, not with what an audit row may hold.
    public static string Detail(JsonObject record)
    {
        return $"from {Version(record, "fromVersion")} to {Version(record, "toVersion")}";
    }

    private static string Version(JsonObject record, string name)
    {
        var value = Fields.String(record, name);
        return value is not null && VersionPattern().IsMatch(value) ? value : "?";
    }

    // The rows the record asks for and the store does not hold yet; returns how many were
    // written. A record that is not one (no id, no state) writes nothing.
    public static int Write(SqliteStore store, string associationId, JsonObject? record, DateTimeOffset now)
    {
        if (record is null)
        {
            return 0;
        }
        var id = Fields.String(record, "id");
        var state = Fields.String(record, "state");
        if (id is null || !Ulids.IsValid(id) || state is not (Started or Committed or RolledBack))
        {
            return 0;
        }
        var key = MetaKey(id);
        var held = store.GetMeta(key);
        var written = 0;
        if (held is null)
        {
            // Every update begins with its started row, also when this hub first sees the record
            // at its end (the hub was restarting while the update ran): the admin's device is
            // in the log either way.
            var device = Fields.String(record, "deviceId");
            var known = device is not null && Ulids.IsValid(device);
            store.AppendAudit(associationId, AuditEvents.BoxUpdateStarted, now, known ? device : null, role: known ? Roles.Admin : null, detail: Detail(record));
            store.PutMeta(key, Started);
            held = Started;
            written++;
        }
        if (state != Started && held == Started)
        {
            if (state == Committed)
            {
                store.AppendAudit(associationId, AuditEvents.BoxUpdateCommitted, now, detail: Detail(record));
            }
            else
            {
                var code = Fields.String(record, "reasonCode");
                var reason = code is not null && CodePattern().IsMatch(code) ? code : "unknown";
                store.AppendAudit(associationId, AuditEvents.BoxUpdateRolledBack, now, detail: $"{reason}, {Detail(record)}");
            }
            store.PutMeta(key, state);
            written++;
        }
        return written;
    }
}
