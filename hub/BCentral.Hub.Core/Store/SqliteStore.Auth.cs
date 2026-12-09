using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using Microsoft.Data.Sqlite;

namespace BCentral.Hub.Core.Store;

// The auth side of the store (P4-03): the hub's home association and signing key, devices,
// sessions, invitations, peers, audit rows and the event ring. Same rules as the journal side:
// every method takes the tenant, every statement filters on it (the four hub-wide lookups are
// named in Sql.HubWideStatements), nothing secret is stored but the hub's own key and the
// password hashes.
public sealed partial class SqliteStore
{
    private const string MetaHubAssociationId = "hub.associationId";
    private const string MetaHubFormerAssociationIds = "hub.formerAssociationIds";
    private const string MetaHubSigningKey = "hub.signingKey";
    private const string MetaHubEventSeq = "hub.eventSeq";

    // Enrolment codes stay readable for 410 answers for a day after they expired.
    private static readonly TimeSpan InvitationMemory = TimeSpan.FromHours(24);

    // --- the hub's own facts ----------------------------------------------------------------

    // The association this hub serves in phase 4 (one per hub): BCENTRAL_ASSOCIATION_ID when
    // set, else minted on first start and kept in meta. A configured id that differs from the
    // stored one is a misconfiguration, not a migration.
    public string HomeAssociationId(string? configured)
    {
        using var connection = Connect();
        var stored = MetaGet(connection, null, MetaHubAssociationId);
        if (stored is not null)
        {
            // A box that took its internet hub's id at pairing (P5-15) may still be started with
            // the id it was first given: BCENTRAL_ASSOCIATION_ID chooses an id before the first
            // start and nothing after it, so an id this store left is not a misconfiguration.
            if (configured is not null && configured != stored && !FormerIds(connection, null).Contains(configured, StringComparer.Ordinal))
            {
                throw new InvalidOperationException($"BCENTRAL_ASSOCIATION_ID is {configured} but this store belongs to association {stored}");
            }
            return stored;
        }
        var id = configured is null ? Ulids.New() : Ulids.Require(configured, "BCENTRAL_ASSOCIATION_ID");
        // Minted once (P5-17): read again under BEGIN IMMEDIATE, so two processes at the first
        // start agree on one id.
        using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.Serializable, deferred: false);
        var raced = MetaGet(connection, transaction, MetaHubAssociationId);
        if (raced is not null)
        {
            transaction.Commit();
            if (configured is not null && configured != raced)
            {
                throw new InvalidOperationException($"BCENTRAL_ASSOCIATION_ID is {configured} but this store belongs to association {raced}");
            }
            return raced;
        }
        MetaPut(connection, transaction, MetaHubAssociationId, id);
        transaction.Commit();
        return id;
    }

    // --- the association id travels with the pairing (P5-15) --------------------------------

    // The ids this store was keyed by before an adoption, oldest first. A session cookie names
    // the id it was made under, and a box's environment may still name the first one.
    public IReadOnlyList<string> FormerAssociationIds()
    {
        using var connection = Connect();
        return FormerIds(connection, null);
    }

    private static List<string> FormerIds(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var stored = MetaGet(connection, transaction, MetaHubFormerAssociationIds);
        return string.IsNullOrEmpty(stored) ? [] : [.. stored.Split(',')];
    }

    // The entries, incidents and register rows held, in one read: a box with none may take its
    // peer's association id.
    public JournalCounts CountJournal(string associationId)
    {
        using var connection = Connect();
        return CountJournal(connection, null, associationId);
    }

    private static JournalCounts CountJournal(SqliteConnection connection, SqliteTransaction? transaction, string associationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = Sql.JournalCounts;
        Tenant(command.Parameters, associationId);
        using var rows = command.ExecuteReader();
        rows.Read();
        return new JournalCounts(rows.GetInt64(0), rows.GetInt64(1), rows.GetInt64(2));
    }

    // The box takes `adopted` as its association id (sync-protocol.md, "Pairing"), in one
    // transaction: the journal is counted again under the write lock — a box that holds an entry,
    // an incident or a register row changes nothing and the counts say why — then every row
    // keyed by `from` is re-keyed (devices with the id in their JSON, sessions, peers, audit
    // rows, the association's own row, the event ring, the used invitations), the unused
    // invitation codes go, the hub's own identity row in meta names `adopted`, `from` joins the
    // former ids, and the audit row `association_adopted` is written under `adopted`. A fault
    // anywhere rolls all of it back. `step` is told the name of each step as it is done (a test
    // throws from it).
    public AdoptionOutcome AdoptAssociation(string from, string adopted, DateTimeOffset now, string? deviceId = null, string? ip = null, Action<string>? step = null)
    {
        Ulids.Require(from, "from");
        Ulids.Require(adopted, "adopted");
        if (from == adopted)
        {
            throw new ArgumentException("the adopted id is the id the store already has", nameof(adopted));
        }
        return Transact(writer =>
        {
            var connection = writer.Connection;
            var transaction = writer.Transaction;
            if (MetaGet(connection, transaction, MetaHubAssociationId) != from)
            {
                throw new InvalidOperationException($"this store does not belong to association {from}");
            }
            var counts = CountJournal(connection, transaction, from);
            if (!counts.Empty)
            {
                return new AdoptionOutcome(false, counts);
            }
            void Rekey(string sql, string name)
            {
                Execute(connection, transaction, sql, p =>
                {
                    Tenant(p, from);
                    p.AddWithValue("@adopted", adopted);
                });
                step?.Invoke(name);
            }

            var devices = new List<(string DeviceId, JsonObject Device)>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = Sql.AdoptDevicesRead;
                Tenant(command.Parameters, from);
                using var rows = command.ExecuteReader();
                while (rows.Read())
                {
                    devices.Add((rows.GetString(0), Fields.ParseObject(rows.GetString(1))));
                }
            }
            foreach (var (id, device) in devices)
            {
                device["associationId"] = adopted;
                Execute(connection, transaction, Sql.AdoptDevice, p =>
                {
                    Tenant(p, from);
                    p.AddWithValue("@adopted", adopted);
                    p.AddWithValue("@device_id", id);
                    p.AddWithValue("@json", Fields.Serialize(device));
                });
            }
            step?.Invoke("devices");
            Rekey(Sql.AdoptSessions, "sessions");
            Rekey(Sql.AdoptPeers, "peers");
            Rekey(Sql.AdoptAudit, "audit");
            Rekey(Sql.AdoptAssociationRow, "associations");
            Rekey(Sql.AdoptEvents, "events");
            Execute(connection, transaction, Sql.AdoptInvitationsDeleteUnused, p => Tenant(p, from));
            Rekey(Sql.AdoptInvitations, "invitations");
            MetaPut(connection, transaction, MetaHubAssociationId, adopted);
            var former = FormerIds(connection, transaction);
            former.Remove(adopted);
            former.Add(from);
            MetaPut(connection, transaction, MetaHubFormerAssociationIds, string.Join(',', former));
            step?.Invoke("meta");
            Execute(connection, transaction, Sql.AuditInsert, p =>
            {
                Tenant(p, adopted);
                p.AddWithValue("@id", NextAuditId(connection, transaction, adopted));
                p.AddWithValue("@at", Timestamps.Wire(now));
                p.AddWithValue("@event", "association_adopted");
                p.AddWithValue("@device_id", Nullable(deviceId));
                p.AddWithValue("@voucher_device_id", DBNull.Value);
                p.AddWithValue("@role", DBNull.Value);
                p.AddWithValue("@ip", Nullable(ip));
                p.AddWithValue("@detail", "from " + from + " to " + adopted);
            });
            step?.Invoke("audit row");
            return new AdoptionOutcome(true, counts);
        });
    }

    // The hub's ECDSA P-256 key pair, minted on first start; the private key lives in the store
    // (the store is the hub's) and signs the hub's own entries (P4-16, Writer.AppendHubEntry).
    public HubKey HubKey()
    {
        using var connection = Connect();
        return HubKey(connection, null);
    }

    private static HubKey HubKey(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var stored = MetaGet(connection, transaction, MetaHubSigningKey);
        if (stored is not null)
        {
            return new HubKey(Convert.FromBase64String(stored));
        }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pkcs8 = key.ExportPkcs8PrivateKey();
        MetaPut(connection, transaction, MetaHubSigningKey, Convert.ToBase64String(pkcs8));
        return new HubKey(pkcs8);
    }

    // The flag of sync-protocol.md "Signatures": while on, an unsigned entry is refused
    // (signature_required). On for every association (migration 0003, the insert); an operator
    // who must take an unsigned client's entries turns it off with `bcentral signatures off`
    // (P5-10), which calls this. The flag is association data (P5-02): the change is stamped and
    // reaches the paired hubs with the password hashes, newest wins. False: the store holds no
    // such association (a hub that never started), and nothing was set.
    public bool SetRequireSignatures(string associationId, bool required, DateTimeOffset now)
    {
        using var connection = Connect();
        return Execute(connection, null, Sql.AssociationSetRequireSignatures, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@require_signatures", required ? 1 : 0);
            p.AddWithValue("@now", Timestamps.Wire(now));
        }) > 0;
    }

    // The hub's own facts under a key of the caller's (peer login identities, P4-12's cursors).
    public string? GetMeta(string key)
    {
        using var connection = Connect();
        return MetaGet(connection, null, key);
    }

    public void PutMeta(string key, string value)
    {
        using var connection = Connect();
        MetaPut(connection, null, key, value);
    }

    // Every key that starts with `prefix` goes; returns how many rows went.
    public int DeleteMetaUnder(string prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        using var connection = Connect();
        return Execute(connection, null, Sql.MetaDeletePrefix, p => p.AddWithValue("@prefix", prefix));
    }

    // --- associations -----------------------------------------------------------------------

    // The first-start bootstrap: the row is created with the environment's hashes once; a later
    // start never overwrites what POST /admin/password stored.
    public void EnsureAssociation(string associationId, string? staffPasswordHash, string? adminPasswordHash, DateTimeOffset now)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.AssociationInsertIfMissing, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@staff_password_hash", Nullable(staffPasswordHash));
            p.AddWithValue("@admin_password_hash", Nullable(adminPasswordHash));
            p.AddWithValue("@now", Timestamps.Wire(now));
        });
    }

    public AssociationRow? Association(string associationId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.AssociationById;
        Tenant(command.Parameters, associationId);
        using var rows = command.ExecuteReader();
        if (!rows.Read())
        {
            return null;
        }
        return new AssociationRow(rows.IsDBNull(0) ? null : rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1), rows.GetInt64(2) != 0, rows.GetString(3));
    }

    // A peer's version of the association data (POST /sync/association): taken when `updatedAt`
    // (the wire spelling, Timestamps.Wire) is newer than what is held; false when ours is as new
    // or newer. On equal stamps nothing is replaced, but a requirement the peer has on is turned
    // on here too (a peer can turn it on, never off, without being the newer version).
    public bool ReplaceAssociationDataIfNewer(string associationId, string staffPasswordHash, string adminPasswordHash, bool requireSignatures, string updatedAt)
    {
        using var connection = Connect();
        var replaced = Execute(connection, null, Sql.AssociationReplaceIfNewer, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@staff_password_hash", staffPasswordHash);
            p.AddWithValue("@admin_password_hash", adminPasswordHash);
            p.AddWithValue("@require_signatures", requireSignatures ? 1 : 0);
            p.AddWithValue("@updated_at", updatedAt);
        }) > 0;
        if (!replaced && requireSignatures)
        {
            Execute(connection, null, Sql.AssociationRequireSignaturesOn, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@updated_at", updatedAt);
            });
        }
        return replaced;
    }

    // The peer's version taken by a hub that holds no hash for a role (it has no version of its
    // own); false when both hashes are held, and then nothing changed.
    public bool ReplaceAssociationData(string associationId, string staffPasswordHash, string adminPasswordHash, bool requireSignatures, string updatedAt)
    {
        using var connection = Connect();
        return Execute(connection, null, Sql.AssociationReplaceIfIncomplete, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@staff_password_hash", staffPasswordHash);
            p.AddWithValue("@admin_password_hash", adminPasswordHash);
            p.AddWithValue("@require_signatures", requireSignatures ? 1 : 0);
            p.AddWithValue("@updated_at", updatedAt);
        }) > 0;
    }

    // `role` is "staff" or "admin" (PasswordChange.role).
    public void SetPasswordHash(string associationId, string role, string hash, DateTimeOffset now)
    {
        var sql = role switch
        {
            "staff" => Sql.AssociationSetStaffHash,
            "admin" => Sql.AssociationSetAdminHash,
            _ => throw new ArgumentException("role must be staff or admin", nameof(role)),
        };
        using var connection = Connect();
        Execute(connection, null, sql, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@hash", hash);
            p.AddWithValue("@now", Timestamps.Wire(now));
        });
    }

    // --- devices ----------------------------------------------------------------------------

    public DeviceRow? Device(string associationId, string deviceId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.DeviceById;
        Tenant(command.Parameters, associationId);
        command.Parameters.AddWithValue("@device_id", deviceId);
        using var rows = command.ExecuteReader();
        if (!rows.Read())
        {
            return null;
        }
        return new DeviceRow(associationId, Fields.ParseObject(rows.GetString(0)), rows.IsDBNull(1) ? null : rows.GetString(1));
    }

    // Login names a device and no tenant (Sql.HubWideStatements).
    public DeviceRow? DeviceAnyTenant(string deviceId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.DeviceByIdAnyTenant;
        command.Parameters.AddWithValue("@device_id", deviceId);
        using var rows = command.ExecuteReader();
        if (!rows.Read())
        {
            return null;
        }
        return new DeviceRow(rows.GetString(0), Fields.ParseObject(rows.GetString(1)), rows.IsDBNull(2) ? null : rows.GetString(2));
    }

    // `publicKey` is the "x|y" spelling (DeviceKeys.Thumbprint in the HTTP layer).
    public JsonObject? DeviceByPublicKey(string associationId, string publicKey)
    {
        return QueryOne(Sql.DeviceByPublicKey, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@public_key", publicKey);
        });
    }

    // Newest enrolment first (ULIDs are time-ordered).
    public IReadOnlyList<DeviceRow> AllDevices(string associationId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.DevicesAll;
        Tenant(command.Parameters, associationId);
        var result = new List<DeviceRow>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result.Add(new DeviceRow(associationId, Fields.ParseObject(rows.GetString(0)), rows.IsDBNull(1) ? null : rows.GetString(1)));
        }
        return result;
    }

    // GET /sync/devices: updatedAt strictly after `since`, by updatedAt then deviceId.
    public MutablePage DevicesSince(string associationId, string? since, int limit, string? cursor = null)
    {
        return PageByUpdatedAt(Sql.DevicesSince, associationId, since, limit, cursor, "deviceId");
    }

    public void TouchDevice(string associationId, string deviceId, DateTimeOffset now)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.DeviceTouch, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@device_id", deviceId);
            p.AddWithValue("@last_seen_at", Timestamps.Wire(now));
        });
    }

    public UpsertOutcome UpsertDevice(string associationId, JsonObject device, string publicKey)
    {
        return Transact(writer => writer.UpsertDevice(associationId, device, publicKey));
    }

    // --- sessions ---------------------------------------------------------------------------

    // `id` is the hash of the cookie's token (the HTTP layer hashes; a copied store logs nobody in).
    public void CreateSession(string associationId, string id, string deviceId, DateTimeOffset now, DateTimeOffset expiresAt, JsonObject session)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.SessionInsert, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
            p.AddWithValue("@device_id", deviceId);
            p.AddWithValue("@created_at", Timestamps.Wire(now));
            p.AddWithValue("@expires_at", Timestamps.Sortable(expiresAt));
            p.AddWithValue("@json", Fields.Serialize(session));
        });
    }

    public SessionRow? Session(string associationId, string id)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.SessionWithDevice;
        Tenant(command.Parameters, associationId);
        command.Parameters.AddWithValue("@id", id);
        using var rows = command.ExecuteReader();
        if (!rows.Read())
        {
            return null;
        }
        return new SessionRow(rows.GetString(0), Timestamps.Parse(rows.GetString(1)), Fields.ParseObject(rows.GetString(2)), Fields.ParseObject(rows.GetString(3)));
    }

    public void SlideSession(string associationId, string id, DateTimeOffset expiresAt)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.SessionSlide, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
            p.AddWithValue("@expires_at", Timestamps.Sortable(expiresAt));
        });
    }

    public void DeleteSession(string associationId, string id)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.SessionDelete, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
        });
    }

    public int DeleteSessionsForDevice(string associationId, string deviceId)
    {
        using var connection = Connect();
        return Execute(connection, null, Sql.SessionsDeleteForDevice, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@device_id", deviceId);
        });
    }

    public int DeleteSessionsForRole(string associationId, string role)
    {
        using var connection = Connect();
        return Execute(connection, null, Sql.SessionsDeleteForRole, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@role", role);
        });
    }

    public int DeleteExpiredSessions(string associationId, DateTimeOffset now)
    {
        using var connection = Connect();
        return Execute(connection, null, Sql.SessionsDeleteExpired, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@now", Timestamps.Sortable(now));
        });
    }

    // Whether the device holds a live session here: the staff password is asked only when it does not.
    public bool HasLiveSession(string associationId, string deviceId, DateTimeOffset now)
    {
        using var connection = Connect();
        return Scalar(connection, null, Sql.SessionLiveForDevice, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@device_id", deviceId);
            p.AddWithValue("@now", Timestamps.Sortable(now));
        }) is not null;
    }

    // Device.sessions: the live sessions per device on this hub; a device without one is absent.
    public IReadOnlyDictionary<string, long> LiveSessionCounts(string associationId, DateTimeOffset now)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.SessionsLiveCounts;
        Tenant(command.Parameters, associationId);
        command.Parameters.AddWithValue("@now", Timestamps.Sortable(now));
        var result = new Dictionary<string, long>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result[rows.GetString(0)] = rows.GetInt64(1);
        }
        return result;
    }

    // --- invitations ------------------------------------------------------------------------

    // The open codes of `role` in the association, soonest to expire first (the caps, P5-02).
    public IReadOnlyList<OpenInvitation> OpenInvitations(string associationId, string role, DateTimeOffset now)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.InvitationsOpen;
        Tenant(command.Parameters, associationId);
        command.Parameters.AddWithValue("@role", role);
        command.Parameters.AddWithValue("@now", Timestamps.Sortable(now));
        var result = new List<OpenInvitation>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result.Add(new OpenInvitation(rows.IsDBNull(0) ? null : rows.GetString(0), Timestamps.Parse(rows.GetString(1))));
        }
        return result;
    }

    public string CreateInvitation(string associationId, string code, string role, string? name, string? voucherDeviceId, DateTimeOffset now, DateTimeOffset expiresAt, string? forDeviceId = null)
    {
        var id = Ulids.New();
        using var connection = Connect();
        Execute(connection, null, Sql.InvitationInsert, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
            p.AddWithValue("@code", code);
            p.AddWithValue("@role", role);
            p.AddWithValue("@name", Nullable(name));
            p.AddWithValue("@voucher_device_id", Nullable(voucherDeviceId));
            p.AddWithValue("@for_device_id", Nullable(forDeviceId));
            p.AddWithValue("@created_at", Timestamps.Wire(now));
            p.AddWithValue("@expires_at", Timestamps.Sortable(expiresAt));
        });
        return id;
    }

    // Every code that expired less than a day ago or has not expired (Sql.HubWideStatements):
    // the caller compares the offered code with each in constant time.
    public IReadOnlyList<InvitationRow> RecentInvitations(DateTimeOffset now)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.InvitationsRecentAnyTenant;
        command.Parameters.AddWithValue("@since", Timestamps.Sortable(now - InvitationMemory));
        var result = new List<InvitationRow>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result.Add(new InvitationRow(
                rows.GetString(0),
                rows.GetString(1),
                rows.GetString(2),
                rows.GetString(3),
                rows.IsDBNull(4) ? null : rows.GetString(4),
                rows.IsDBNull(5) ? null : rows.GetString(5),
                Timestamps.Parse(rows.GetString(6)),
                rows.GetInt64(7),
                !rows.IsDBNull(8),
                rows.GetInt64(9) != 0,
                rows.IsDBNull(10) ? null : rows.GetString(10)));
        }
        return result;
    }

    public void MarkInvitationUsed(string associationId, string id, DateTimeOffset now)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.InvitationMarkUsed, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
            p.AddWithValue("@used_at", Timestamps.Wire(now));
        });
    }

    // A wrong guess counts against every open code; a code that has taken more than `allowed`
    // wrong guesses dies (Sql.HubWideStatements).
    public void CountWrongGuess(int allowed)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.InvitationsCountWrongGuessAnyTenant, p => p.AddWithValue("@allowed", allowed));
    }

    public int KillOpenInvitations(string associationId)
    {
        using var connection = Connect();
        return Execute(connection, null, Sql.InvitationsKillOpen, p => Tenant(p, associationId));
    }

    // --- peers ------------------------------------------------------------------------------

    public void UpsertPeer(string associationId, JsonObject peer)
    {
        using var connection = Connect();
        Execute(connection, null, Sql.PeerUpsert, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", Fields.RequireString(peer, "id"));
            p.AddWithValue("@hub_id", Fields.RequireString(peer, "hubId"));
            p.AddWithValue("@url", Fields.RequireString(peer, "url"));
            p.AddWithValue("@updated_at", Timestamps.Sortable(Fields.RequireString(peer, "updatedAt")));
            p.AddWithValue("@json", Fields.Serialize(peer));
        });
    }

    public IReadOnlyList<JsonObject> Peers(string associationId)
    {
        return Query(Sql.PeersAll, p => Tenant(p, associationId));
    }

    public JsonObject? Peer(string associationId, string id)
    {
        return QueryOne(Sql.PeerById, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
        });
    }

    public JsonObject? PeerByHubId(string associationId, string hubId)
    {
        return QueryOne(Sql.PeerByHubId, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@hub_id", hubId);
        });
    }

    public int DeletePeer(string associationId, string id)
    {
        using var connection = Connect();
        return Execute(connection, null, Sql.PeerDelete, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
        });
    }

    // Every peer's origin, for the CORS allowlist (Sql.HubWideStatements).
    public IReadOnlyList<string> PeerUrlsAnyTenant()
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.PeerUrlsAnyTenant;
        var result = new List<string>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result.Add(rows.GetString(0));
        }
        return result;
    }

    // --- audit ------------------------------------------------------------------------------

    // One journal-independent row (AuditRow in the contract). `detail` is a reason code or an
    // id, never a secret: the caller is responsible, and the no-secrets test reads the rows.
    public string AppendAudit(string associationId, string eventName, DateTimeOffset at, string? deviceId = null, string? voucherDeviceId = null, string? role = null, string? ip = null, string? detail = null)
    {
        return Transact(writer =>
        {
            var id = NextAuditId(writer.Connection, writer.Transaction, associationId);
            Execute(writer.Connection, writer.Transaction, Sql.AuditInsert, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
                p.AddWithValue("@at", Timestamps.Wire(at));
                p.AddWithValue("@event", eventName);
                p.AddWithValue("@device_id", Nullable(deviceId));
                p.AddWithValue("@voucher_device_id", Nullable(voucherDeviceId));
                p.AddWithValue("@role", Nullable(role));
                p.AddWithValue("@ip", Nullable(ip));
                p.AddWithValue("@detail", Nullable(detail));
            });
            return id;
        });
    }

    // The id of the next audit row: a fresh ULID when that sorts above every row the association
    // has, else the id one above the newest. The log is read by id, newest first (AuditPage), and
    // a fresh ULID is its millisecond and 80 random bits: two rows written within one millisecond
    // came out in either order, so an update's `started` row could stand after the row that ended
    // it (P5-24; the test that showed it failed on a runner whose disk commits in under a
    // millisecond). The same rule keeps the order when the clock steps back. Read and written in
    // the caller's write transaction, so two writers cannot take the same id.
    private static string NextAuditId(SqliteConnection connection, SqliteTransaction transaction, string associationId)
    {
        var fresh = Ulids.New();
        var newest = Scalar(connection, transaction, Sql.AuditNewest, p => Tenant(p, associationId));
        return newest is null || string.CompareOrdinal(fresh, newest) > 0 ? fresh : Ulids.After(newest);
    }

    // Newest first; rows with an id below `before` (null: from the newest).
    public IReadOnlyList<JsonObject> AuditPage(string associationId, string? before, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.AuditPage;
        Tenant(command.Parameters, associationId);
        // '~' sorts above every ULID character.
        command.Parameters.AddWithValue("@before", before ?? "~");
        command.Parameters.AddWithValue("@limit", limit);
        var result = new List<JsonObject>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            var row = new JsonObject
            {
                ["id"] = rows.GetString(0),
                ["at"] = rows.GetString(1),
                ["event"] = rows.GetString(2),
            };
            AddIfPresent(row, "deviceId", rows, 3);
            AddIfPresent(row, "voucherDeviceId", rows, 4);
            AddIfPresent(row, "role", rows, 5);
            AddIfPresent(row, "ip", rows, 6);
            AddIfPresent(row, "detail", rows, 7);
            result.Add(row);
        }
        return result;
    }

    private static void AddIfPresent(JsonObject row, string name, SqliteDataReader rows, int column)
    {
        if (!rows.IsDBNull(column))
        {
            row[name] = rows.GetString(column);
        }
    }

    // --- events -----------------------------------------------------------------------------

    // Appends one event under the next hub-wide sequence and trims the tenant's ring to `ring`
    // sequences below it, in one transaction. Returns the sequence.
    public long AppendEvent(string associationId, string eventName, JsonNode data, DateTimeOffset at, int ring)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ring, 1);
        return Transact(writer =>
        {
            var seq = long.Parse(MetaGet(writer.Connection, writer.Transaction, MetaHubEventSeq) ?? "0", CultureInfo.InvariantCulture) + 1;
            Execute(writer.Connection, writer.Transaction, Sql.EventInsert, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@seq", seq);
                p.AddWithValue("@event", eventName);
                p.AddWithValue("@at", Timestamps.Wire(at));
                p.AddWithValue("@data", Fields.Serialize(data));
            });
            Execute(writer.Connection, writer.Transaction, Sql.EventsTrim, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@below", seq - ring);
            });
            MetaPut(writer.Connection, writer.Transaction, MetaHubEventSeq, seq.ToString(CultureInfo.InvariantCulture));
            return seq;
        });
    }

    public long EventSeq()
    {
        using var connection = Connect();
        return long.Parse(MetaGet(connection, null, MetaHubEventSeq) ?? "0", CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<EventRow> EventsAfter(string associationId, long afterSeq, int limit)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.EventsAfter;
        Tenant(command.Parameters, associationId);
        command.Parameters.AddWithValue("@seq", afterSeq);
        command.Parameters.AddWithValue("@limit", limit);
        var result = new List<EventRow>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result.Add(new EventRow(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3)));
        }
        return result;
    }

    // The oldest sequence the tenant's ring still holds; null when the ring is empty.
    public long? OldestEventSeq(string associationId)
    {
        using var connection = Connect();
        var value = Scalar(connection, null, Sql.EventsOldest, p => Tenant(p, associationId));
        return value is null ? null : long.Parse(value, CultureInfo.InvariantCulture);
    }

    public sealed partial class Writer
    {
        internal SqliteConnection Connection => connection;
        internal SqliteTransaction Transaction => transaction;

        // The newest-updatedAt rule for a device (sync-protocol.md), with `revoked: true` sticky:
        // a held revocation never gives way, whatever the candidate's timestamp. The Device shape
        // is the contract's (sync-api.openapi.yaml), checked by the HTTP layer before this call.
        public UpsertOutcome UpsertDevice(string associationId, JsonObject device, string publicKey)
        {
            var id = Fields.RequireString(device, "deviceId");
            var held = QueryOne(connection, transaction, Sql.DeviceById, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@device_id", id);
            });
            if (held is not null)
            {
                var heldRevoked = Fields.Boolean(held, "revoked") ?? false;
                var candidateRevoked = Fields.Boolean(device, "revoked") ?? false;
                if (heldRevoked && !candidateRevoked)
                {
                    return UpsertOutcome.Known;
                }
                if (!Merge.NewestWins.Replaces(device, held))
                {
                    return UpsertOutcome.Known;
                }
            }
            Execute(connection, transaction, Sql.DeviceUpsert, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@device_id", id);
                p.AddWithValue("@role", Fields.RequireString(device, "role"));
                p.AddWithValue("@revoked", (Fields.Boolean(device, "revoked") ?? false) ? 1 : 0);
                p.AddWithValue("@updated_at", Timestamps.Sortable(Fields.RequireString(device, "updatedAt")));
                p.AddWithValue("@json", Fields.Serialize(device));
                p.AddWithValue("@public_key", publicKey);
            });
            return UpsertOutcome.Accepted;
        }
    }
}
