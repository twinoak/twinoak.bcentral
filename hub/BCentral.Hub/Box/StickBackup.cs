using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;
using BCentral.Hub.Peers;

namespace BCentral.Hub.Box;

// The hub's share of a backup to the USB stick (P5-12; box/agent/box_backup.py does the rest as
// root on the host: the stick, the encryption, the schedule). Two commands of the CLI, both run
// by the agent in the hub's container:
//   `bcentral backup-info`       what the journal holds right now, as one JSON line: the counts,
//                                every device's highest deviceSeq, and the change marker the
//                                agent compares with the newest copy's;
//   `bcentral backup-set <dir>`  the files of one copy, unencrypted, into <dir> (the agent
//                                encrypts them onto the stick and deletes the directory):
//                                store.sqlite — the SQLite backup API's copy, integrity-checked —
//                                journal-export.json — the association's journal in the export's
//                                envelope, with the devices' keys, so `bcentral verify` checks
//                                it on any laptop — and info.json, the same facts as backup-info.
public static class StickBackup
{
    public const string StoreFile = "store.sqlite";
    public const string ExportFile = "journal-export.json";
    public const string InfoFile = "info.json";

    // What the journal holds: nothing here is a secret (ids, counts, times).
    public static JsonObject Info(SqliteStore store, string associationId)
    {
        var summary = store.Summary(associationId);
        var devices = summary.Devices.OrderBy(d => d.DeviceId, StringComparer.Ordinal).ToList();
        var entries = devices.Sum(d => d.MaxSeq);
        var marker = new StringBuilder();
        foreach (var device in devices)
        {
            marker.Append(device.DeviceId).Append('=').Append(device.MaxSeq.ToString(CultureInfo.InvariantCulture)).Append(';');
        }
        // The change marker (docs/open-questions.md 3.23): anything the hub would sync moves it —
        // a new entry (a device's maxSeq), an incident or a register change (their newest
        // updatedAt). A device, a session or a peer round does not: a box that is merely on
        // writes nothing.
        marker.Append("incidents=").Append(summary.IncidentsUpdatedAt ?? "").Append(";register=").Append(summary.RegisterUpdatedAt ?? "");
        return new JsonObject
        {
            ["associationId"] = associationId,
            ["hubId"] = store.Identity.DeviceId,
            ["schemaVersion"] = Migrator.SchemaVersion(),
            ["hubVersion"] = HubOptions.HubVersion,
            ["entries"] = entries,
            ["incidents"] = store.AllIncidents(associationId).Count,
            ["register"] = store.AllRegisterEntries(associationId).Count,
            ["devices"] = new JsonArray(devices.Select(d => (JsonNode)new JsonObject { ["deviceId"] = d.DeviceId, ["maxSeq"] = d.MaxSeq }).ToArray()),
            ["marker"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(marker.ToString()))),
        };
    }

    // The association's whole journal in the export's envelope (contract/journal.schema.json),
    // exported by this hub: every incident, register entry and entry it holds, each entry with
    // the signature its device gave it, and the devices with their keys.
    public static JsonObject Export(SqliteStore store, string associationId, DateTimeOffset now)
    {
        return new JsonObject
        {
            ["format"] = "bcentral-journal",
            ["version"] = 1,
            ["deviceId"] = store.Identity.DeviceId,
            ["exportedAt"] = Timestamps.Wire(now),
            ["incidents"] = Array(store.AllIncidents(associationId)),
            ["register"] = Array(store.AllRegisterEntries(associationId)),
            ["entries"] = Array(store.AllEntries(associationId)),
            ["devices"] = new JsonArray(store.AllDevices(associationId)
                .OrderBy(row => Fields.RequireString(row.Device, "deviceId"), StringComparer.Ordinal)
                .Select(row => (JsonNode)ExportDevice(row.Device))
                .ToArray()),
        };
    }

    // The schema's device: what a verifier needs and nothing else of the row.
    private static JsonObject ExportDevice(JsonObject device)
    {
        var copy = new JsonObject
        {
            ["deviceId"] = Fields.RequireString(device, "deviceId"),
            ["name"] = Fields.RequireString(device, "name"),
            ["role"] = Fields.RequireString(device, "role"),
            ["publicKey"] = Fields.Clone(Devices.PublicKey(device)),
        };
        if (device["previousKeys"] is JsonArray previous)
        {
            copy["previousKeys"] = previous.DeepClone();
        }
        copy["revoked"] = Devices.IsRevoked(device);
        return copy;
    }

    private static JsonArray Array(IEnumerable<JsonObject> rows)
    {
        return new JsonArray(rows.Select(row => (JsonNode)Fields.Clone(row)).ToArray());
    }

    // The three files of one copy into `directory` (made here; it must not hold them already).
    public static JsonObject WriteSet(SqliteStore store, string associationId, string directory, DateTimeOffset now)
    {
        Directory.CreateDirectory(directory);
        store.BackupTo(Path.Combine(directory, StoreFile));
        var export = Export(store, associationId, now);
        var failure = store.Validator.Check(Core.Validation.SchemaShape.Envelope, export);
        if (failure is not null)
        {
            throw new InvalidOperationException($"the journal export is not the contract's envelope: {failure}");
        }
        File.WriteAllText(Path.Combine(directory, ExportFile), Fields.Serialize(export) + "\n");
        var info = Info(store, associationId);
        File.WriteAllText(Path.Combine(directory, InfoFile), Fields.Serialize(info) + "\n");
        return info;
    }
}

// The takeover's hub side (P5-12; contract/sync-protocol.md, "Box lifecycle"): a spare box has
// been given a dead box's /data from a backup, and before its hub starts the agent runs
// `bcentral takeover --backup-at <time>` on the restored store. The hub's identity is rotated,
// not cloned: a new hubId and signing key, numbered from 1, so nothing the spare writes can
// collide with what the dead box wrote after the copy. The dead box's device row stays — its
// entries must verify for ever — and is revoked; the new row says who it succeeds. The dead
// box's private key is kept for exactly one more use per paired internet hub: the next round
// logs in with it once, announces the successor (POST /peers/succession), and forgets it.
public static class Takeover
{
    public const string MetaPreviousHubId = "takeover.previousHubId";
    public const string MetaPreviousKey = "takeover.previousKey";
    public const string MetaBackupAt = "takeover.backupAt";
    public const string MetaAt = "takeover.at";
    // When an entry the dead box wrote after the takeover reached this hub: it is still running.
    public const string MetaOldBoxSeenAt = "takeover.oldBoxSeenAt";
    private const string PendingPrefix = "takeover.pending.";

    public sealed record Result(string PreviousHubId, string HubId);

    public static string PendingKey(string peerId)
    {
        return PendingPrefix + peerId;
    }

    public static string AuditDetail(string newHubId, string backupAt)
    {
        return $"taken over by {newHubId} from backup {backupAt}";
    }

    // On the restored store, the hub not running. The store instance is stale afterwards (it
    // holds the old identity): the caller opens it again.
    public static Result Run(SqliteStore store, string associationId, string name, DateTimeOffset now, string backupAt)
    {
        if (store.GetMeta(MetaPreviousHubId) is { Length: > 0 } already && store.GetMeta(MetaBackupAt) == backupAt)
        {
            // The same takeover run twice (the agent was interrupted after this step): done.
            return new Result(already, store.Identity.DeviceId);
        }
        var previousHubId = store.Identity.DeviceId;
        var previousKey = store.HubKey();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = DeviceKeys.ToJwk(key);
        var hubId = Ulids.New();

        if (store.Device(associationId, previousHubId) is { } old && !Devices.IsRevoked(old.Device))
        {
            var revoked = Devices.Revoked(old.Device, now);
            store.UpsertDevice(associationId, revoked, DeviceKeys.Thumbprint(Devices.PublicKey(revoked)));
        }
        store.DeleteSessionsForDevice(associationId, previousHubId);
        var successor = Devices.New(hubId, associationId, name, Roles.Hub, publicKey, now, Devices.EnrolledBy.Takeover, previousHubId, hubId);
        store.UpsertDevice(associationId, successor, DeviceKeys.Thumbprint(publicKey));

        store.PutMeta(MetaPreviousHubId, previousHubId);
        store.PutMeta(MetaPreviousKey, Convert.ToBase64String(previousKey.Pkcs8PrivateKey));
        store.PutMeta(MetaBackupAt, backupAt);
        store.PutMeta(MetaAt, Timestamps.Wire(now));
        store.DeleteMetaUnder(MetaOldBoxSeenAt);
        foreach (var peer in store.Peers(associationId))
        {
            if (Fields.String(peer, "role") != HubOptions.RoleInternet)
            {
                continue;
            }
            // The spare logs in as itself from now on; the announcement comes first (PeerSyncService).
            var peerId = Fields.RequireString(peer, "id");
            store.PutMeta(PendingKey(peerId), "1");
            store.PutMeta(Peering.LoginDeviceKey(peerId), hubId);
        }
        store.AppendAudit(associationId, AuditEvents.HubTakenOver, now, previousHubId, role: Roles.Hub, detail: AuditDetail(hubId, backupAt));
        store.ReplaceIdentity(hubId, key.ExportPkcs8PrivateKey());
        return new Result(previousHubId, hubId);
    }

    public static bool Pending(SqliteStore store, string peerId)
    {
        return store.GetMeta(PendingKey(peerId)) == "1";
    }

    // The peer knows the successor: nothing is pending for it, and when it was the last one the
    // dead box's private key goes — it has done the one thing it was kept for.
    public static void Announced(SqliteStore store, string associationId, string peerId)
    {
        store.DeleteMetaUnder(PendingKey(peerId));
        if (!store.Peers(associationId).Any(peer => Pending(store, Fields.RequireString(peer, "id"))))
        {
            store.DeleteMetaUnder(MetaPreviousKey);
        }
    }

    // The `takeover` block of BoxStatus: null on a box that was set up, not taken over.
    public static JsonObject? Status(SqliteStore store, string associationId)
    {
        var previous = store.GetMeta(MetaPreviousHubId);
        if (string.IsNullOrEmpty(previous))
        {
            return null;
        }
        var seen = store.GetMeta(MetaOldBoxSeenAt);
        return new JsonObject
        {
            ["at"] = store.GetMeta(MetaAt),
            ["backupAt"] = store.GetMeta(MetaBackupAt),
            ["previousHubId"] = previous,
            ["announced"] = !store.Peers(associationId).Any(peer => Pending(store, Fields.RequireString(peer, "id"))),
            ["oldBoxSeenAt"] = string.IsNullOrEmpty(seen) ? null : seen,
        };
    }
}
