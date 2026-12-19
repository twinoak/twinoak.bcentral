using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Validation;
using Microsoft.Data.Sqlite;

namespace BCentral.Hub.Core.Store;

// The hub's store: one SQLite file, WAL, a busy timeout, one connection per operation. Entries
// are appended and never changed; incidents and register entries are replaced whole by the
// newest version; everything is validated against the contract schema before it is written.
// Every method takes the tenant (the association's id) and every statement filters on it. The
// journal side is here; devices, sessions, invitations, peers, audit and the event ring (P4-03)
// are in SqliteStore.Auth.cs.
public sealed partial class SqliteStore
{
    public const string FileName = "bcentral.sqlite";
    private const string MetaHubDeviceId = "hub.deviceId";
    private const string MetaHubDeviceSeq = "hub.deviceSeq";
    // SQLite's own wait for a lock another process holds (`backup`, `backup-set`, `takeover`, a
    // second opener), and the limit of a writer's wait at this process's gate (P5-26).
    public const int BusyTimeoutSeconds = 10;
    private const int SqliteBusy = 5;

    private readonly string connectionString;
    private readonly WriterGate writers;
    // The hub's own signing key (P4-16): every entry the hub writes is signed with it in the
    // transaction that stores it. One handle, guarded: ECDsa is not thread-safe, and the radio
    // service and the HTTP layer write from different threads.
    private readonly System.Security.Cryptography.ECDsa signingKey;
    private readonly object signingGate = new();

    private SqliteStore(string path, SchemaValidator validator, HubIdentity identity, HubKey hubKey)
    {
        Path = path;
        Validator = validator;
        Identity = identity;
        connectionString = ConnectionString(path);
        writers = GateOf(path);
        signingKey = Signing.FromPkcs8(hubKey.Pkcs8PrivateKey);
    }

    public string Path { get; }
    // The queue every write transaction of this store file begins behind (P5-26): one per path
    // in the process, so a second SqliteStore on the same file stands in the same queue.
    public WriterGate Writers => writers;

    private static WriterGate GateOf(string path)
    {
        return WriterGate.For(path, TimeSpan.FromSeconds(BusyTimeoutSeconds));
    }
    public SchemaValidator Validator { get; }
    public HubIdentity Identity { get; }

    // The hub's public key as a JWK: the one GET /.well-known/bcentral-hub.json publishes and
    // the hub's own device row carries, so every peer verifies the hub's entries against it.
    public JsonObject PublicKey
    {
        get
        {
            lock (signingGate)
            {
                return Signing.ToJwk(signingKey);
            }
        }
    }

    // The signature of one of the hub's own entries (Signing.SignEntry with the hub's key).
    public string SignOwnEntry(JsonObject entry)
    {
        lock (signingGate)
        {
            return Signing.SignEntry(signingKey, entry);
        }
    }

    // Opens (creating the file and applying the migrations when needed) and mints the hub's
    // own deviceId and signing key on the first start.
    public static SqliteStore Open(string path, SchemaValidator validator)
    {
        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        // The opener writes too — the migrator begins a transaction on every open — so it takes
        // its turn with the writers of this process (P5-26), with the opener's own, longer wait.
        // Against another process's opener there is SQLite's wait, as before.
        var gate = GateOf(path);
        gate.Enter(TimeSpan.FromSeconds(Migrator.BusyTimeoutSeconds));
        try
        {
            using var connection = new SqliteConnection(ConnectionString(path));
            connection.Open();
            Migrator.Apply(connection);
            // The identity is minted once. Two openers of a new store (P5-17) would each mint one
            // and the later write would win under the first one's feet, so a missing identity is
            // read again under BEGIN IMMEDIATE and minted there: the second opener finds the first's.
            var deviceId = MetaGet(connection, null, MetaHubDeviceId);
            var storedKey = MetaGet(connection, null, MetaHubSigningKey);
            if (deviceId is null || storedKey is null)
            {
                using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.Serializable, deferred: false);
                deviceId = MetaGet(connection, transaction, MetaHubDeviceId);
                if (deviceId is null)
                {
                    deviceId = Ulids.New();
                    MetaPut(connection, transaction, MetaHubDeviceId, deviceId);
                    MetaPut(connection, transaction, MetaHubDeviceSeq, "0");
                }
                var minted = HubKey(connection, transaction);
                transaction.Commit();
                return new SqliteStore(path, validator, new HubIdentity(deviceId), minted);
            }
            return new SqliteStore(path, validator, new HubIdentity(deviceId), new HubKey(Convert.FromBase64String(storedKey)));
        }
        finally
        {
            gate.Leave();
        }
    }

    // The data directory's store file (BCENTRAL_DATA, /data in the image).
    public static SqliteStore OpenInDirectory(string dataDirectory, SchemaValidator validator)
    {
        return Open(System.IO.Path.Combine(dataDirectory, FileName), validator);
    }

    private static string ConnectionString(string path)
    {
        return new SqliteConnectionStringBuilder
        {
            DataSource = path,
            DefaultTimeout = BusyTimeoutSeconds,
            Pooling = true,
        }.ToString();
    }

    // --- transactions -----------------------------------------------------------------------

    // One operation that writes: its turn at the gate, a connection, BEGIN IMMEDIATE, the work,
    // COMMIT; the writer's methods see each other's writes, so an envelope's incidents are known
    // to its entries. Every write of the store goes through here (P5-26; WriterGateTests reads
    // the sources): the writers of this process take turns in the order they asked, and one that
    // waits past the gate's limit gets StoreBusyException. So does one that SQLite itself refuses
    // as busy — another process held the file past the busy timeout. Either way nothing of the
    // work is stored.
    public T Transact<T>(Func<Writer, T> work)
    {
        writers.Enter();
        try
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.Serializable, deferred: false);
            var writer = new Writer(this, connection, transaction);
            var result = work(writer);
            transaction.Commit();
            return result;
        }
        catch (SqliteException error) when (error.SqliteErrorCode == SqliteBusy)
        {
            throw new StoreBusyException($"the store was held by another process past its busy timeout of {BusyTimeoutSeconds} s", error);
        }
        finally
        {
            writers.Leave();
        }
    }

    // One statement that writes, as a transaction of its own.
    private int Write(string sql, Action<SqliteParameterCollection> bind)
    {
        return Transact(writer => Execute(writer.Connection, writer.Transaction, sql, bind));
    }

    public void Transact(Action<Writer> work)
    {
        Transact(writer =>
        {
            work(writer);
            return true;
        });
    }

    // --- reads: entries ---------------------------------------------------------------------

    public JsonObject? Entry(string associationId, string id)
    {
        return QueryOne(Sql.EntryById, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
        });
    }

    public IReadOnlyList<JsonObject> AllEntries(string associationId)
    {
        return Query(Sql.EntriesAll, p => Tenant(p, associationId));
    }

    public IReadOnlyList<JsonObject> EntriesForIncident(string associationId, string incidentId)
    {
        return Query(Sql.EntriesForIncident, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@incident_id", incidentId);
        });
    }

    public IReadOnlyList<JsonObject> EntriesReferringTo(string associationId, string id)
    {
        return Query(Sql.EntriesReferringTo, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@refers_to", id);
        });
    }

    public IReadOnlyList<JsonObject> EntriesForCounterparty(string associationId, string counterpartyId)
    {
        return Query(Sql.EntriesForCounterparty, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@counterparty_id", counterpartyId);
        });
    }

    public IReadOnlyList<JsonObject> EntriesByType(string associationId, string type)
    {
        return Query(Sql.EntriesByType, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@type", type);
        });
    }

    // The entries of `type` whose refersTo is an entry of `targetType`.
    public IReadOnlyList<JsonObject> EntriesByTypeReferringToType(string associationId, string type, string targetType)
    {
        return Query(Sql.EntriesByTypeReferringToType, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@type", type);
            p.AddWithValue("@target_type", targetType);
        });
    }

    // counterpartyId → the newest timestamp among its entries of `type`, in the sort column's
    // spelling (Timestamps.Sortable: string order is instant order).
    public IReadOnlyDictionary<string, string> NewestPerCounterparty(string associationId, string type)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = Sql.EntriesNewestPerCounterparty;
        Tenant(command.Parameters, associationId);
        command.Parameters.AddWithValue("@type", type);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result[rows.GetString(0)] = rows.GetString(1);
        }
        return result;
    }

    public JsonObject? EntryByDedupeKey(string associationId, string dedupeKey)
    {
        return QueryOne(Sql.EntryByDedupeKey, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@dedupe_key", dedupeKey);
        });
    }

    // GET /sync/since: the entries of `deviceId` with deviceSeq > afterSeq, at most `limit`;
    // null when the tenant holds nothing of that device (the route answers 404).
    public EntriesPage? Since(string associationId, string deviceId, long afterSeq, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        using var connection = Connect();
        var known = Scalar(connection, null, Sql.EntriesDeviceKnown, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@device_id", deviceId);
        });
        if (known is null)
        {
            return null;
        }
        var rows = Query(connection, null, Sql.EntriesSince, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@device_id", deviceId);
            p.AddWithValue("@seq", afterSeq);
            p.AddWithValue("@limit", limit + 1);
        });
        var more = rows.Count > limit;
        var page = more ? rows.Take(limit).ToList() : rows;
        long? nextSeq = more ? Fields.RequireInteger(page[^1], "deviceSeq") : null;
        return new EntriesPage(deviceId, page, nextSeq);
    }

    // GET /sync/summary: every device the tenant has entries from with its highest deviceSeq,
    // and the newest updatedAt of incidents, register and devices (null when none).
    public SyncSummary Summary(string associationId)
    {
        using var connection = Connect();
        var devices = new List<DeviceWatermark>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = Sql.EntriesWatermarks;
            Tenant(command.Parameters, associationId);
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                devices.Add(new DeviceWatermark(rows.GetString(0), rows.GetInt64(1)));
            }
        }
        var incident = QueryOne(connection, null, Sql.IncidentsNewest, p => Tenant(p, associationId));
        var register = QueryOne(connection, null, Sql.RegisterNewest, p => Tenant(p, associationId));
        var device = QueryOne(connection, null, Sql.DevicesNewest, p => Tenant(p, associationId));
        return new SyncSummary(
            devices,
            incident is null ? null : Fields.String(incident, "updatedAt"),
            register is null ? null : Fields.String(register, "updatedAt"),
            device is null ? null : Fields.String(device, "updatedAt"));
    }

    // --- reads: incidents and register ------------------------------------------------------

    public JsonObject? Incident(string associationId, string id)
    {
        return QueryOne(Sql.IncidentById, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
        });
    }

    public IReadOnlyList<JsonObject> AllIncidents(string associationId)
    {
        return Query(Sql.IncidentsAll, p => Tenant(p, associationId));
    }

    // GET /sync/incidents: updatedAt strictly after `since` (null: all), by updatedAt then id,
    // continued with the page's Next cursor.
    public MutablePage IncidentsSince(string associationId, string? since, int limit, string? cursor = null)
    {
        return PageByUpdatedAt(Sql.IncidentsSince, associationId, since, limit, cursor);
    }

    public JsonObject? RegisterEntry(string associationId, string id)
    {
        return QueryOne(Sql.RegisterById, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@id", id);
        });
    }

    public IReadOnlyList<JsonObject> AllRegisterEntries(string associationId)
    {
        return Query(Sql.RegisterAll, p => Tenant(p, associationId));
    }

    // The register's radios: every entry with a publicKey, in register order (by id).
    public IReadOnlyList<JsonObject> KeyedRegisterEntries(string associationId)
    {
        return Query(Sql.RegisterKeyed, p => Tenant(p, associationId));
    }

    public IReadOnlyList<JsonObject> RegisterEntriesByPublicKey(string associationId, string publicKey)
    {
        return Query(Sql.RegisterByPublicKey, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@public_key", publicKey);
        });
    }

    public IReadOnlyList<JsonObject> RegisterEntriesByStreet(string associationId, string street)
    {
        return Query(Sql.RegisterByStreet, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@street", street);
        });
    }

    public MutablePage RegisterSince(string associationId, string? since, int limit, string? cursor = null)
    {
        return PageByUpdatedAt(Sql.RegisterSince, associationId, since, limit, cursor);
    }

    // `idField` is the object's id property: "id" for incidents and the register, "deviceId" for devices.
    private MutablePage PageByUpdatedAt(string sql, string associationId, string? since, int limit, string? cursor, string idField = "id")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        // The row-value comparison (updated_at, id) > (@updated_at, @id) pages after a cursor;
        // with `since` alone the id is set above every ULID, so it reads updated_at > since.
        var (afterUpdatedAt, afterId) = ("", "");
        if (cursor is not null)
        {
            (afterUpdatedAt, afterId) = DecodeCursor(cursor);
        }
        else if (since is not null)
        {
            (afterUpdatedAt, afterId) = (Timestamps.Sortable(since), "￿");
        }
        var rows = Query(sql, p =>
        {
            Tenant(p, associationId);
            p.AddWithValue("@updated_at", afterUpdatedAt);
            p.AddWithValue("@id", afterId);
            p.AddWithValue("@limit", limit + 1);
        });
        var more = rows.Count > limit;
        var page = more ? rows.Take(limit).ToList() : rows;
        string? next = null;
        if (more)
        {
            var last = page[^1];
            next = EncodeCursor(Timestamps.Sortable(Fields.RequireString(last, "updatedAt")), Fields.RequireString(last, idField));
        }
        return new MutablePage(page, next);
    }

    // The cursor is opaque to the client: base64url of "<sortable updatedAt>|<id>".
    private static string EncodeCursor(string updatedAt, string id)
    {
        var bytes = Encoding.UTF8.GetBytes(updatedAt + "|" + id);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static (string UpdatedAt, string Id) DecodeCursor(string cursor)
    {
        var padded = cursor.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        string text;
        try
        {
            text = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
        }
        catch (FormatException)
        {
            throw new ArgumentException("the cursor is not one this hub issued", nameof(cursor));
        }
        var bar = text.IndexOf('|');
        if (bar < 0)
        {
            throw new ArgumentException("the cursor is not one this hub issued", nameof(cursor));
        }
        return (text[..bar], text[(bar + 1)..]);
    }

    // --- the hub's own entries --------------------------------------------------------------

    // The single write path for an entry the hub creates itself (P4-05: radio facts): stamps
    // id, deviceId and the next gap-free deviceSeq in the same transaction as the insert, signs
    // it with the hub's own key (P4-16), then validates and stores. A mesh message_in whose
    // dedupeKey is already held is not stored again; the held entry is returned instead. The
    // draft carries everything else (timestamp, clockTrust, operator, type, …).
    public JsonObject AppendHubEntry(string associationId, JsonObject draft)
    {
        return Transact(writer => writer.AppendHubEntry(associationId, draft));
    }

    public long HubDeviceSeq()
    {
        using var connection = Connect();
        return long.Parse(MetaGet(connection, null, MetaHubDeviceSeq) ?? "0", CultureInfo.InvariantCulture);
    }

    // --- backup -----------------------------------------------------------------------------

    // `sqlite3 .backup` through the connection: a consistent copy of the whole file as
    // bcentral-<yyyyMMdd-HHmmss>.sqlite in `directory` (created when missing). Returns the path.
    // Restore is documented in hub/README.md.
    public string Backup(string directory, DateTimeOffset now)
    {
        Directory.CreateDirectory(directory);
        var name = "bcentral-" + now.ToUniversalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".sqlite";
        var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, name));
        if (File.Exists(target))
        {
            throw new IOException($"{target} already exists");
        }
        using var source = Connect();
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ToString());
        destination.Open();
        CopyInto(source, destination);
        return target;
    }

    // The backup API's copy, tried again while the store is busy (P5-17). A command waits for a
    // lock — Microsoft.Data.Sqlite retries it until its timeout — but the backup's step does
    // not: met by a writer at the wrong moment (a checkpoint, the WAL being recovered) it
    // answers "database is locked" at once, and a copy taken from a hub in use failed for no
    // reason a second try would not cure. A step that fails has written nothing anyone reads:
    // the next one starts the copy over. The wait is the store's own busy timeout.
    private static void CopyInto(SqliteConnection source, SqliteConnection destination)
    {
        const int Busy = 5;
        const int Locked = 6;
        var started = System.Diagnostics.Stopwatch.StartNew();
        for (; ; )
        {
            try
            {
                source.BackupDatabase(destination);
                return;
            }
            catch (SqliteException error) when (error.SqliteErrorCode is Busy or Locked && started.Elapsed < TimeSpan.FromSeconds(Migrator.BusyTimeoutSeconds))
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(25));
            }
        }
    }

    // The same consistent copy to an exact path (P5-12, the stick backup's `store.sqlite`), and
    // `PRAGMA integrity_check` over the copy before anyone encrypts it: a copy that does not
    // check is deleted and the call throws, so a damaged store is never carried to the stick as
    // a good backup.
    //
    // The copy is one file and nothing beside it (P5-17). The backup carries the store's header
    // with it, and the header says WAL: whoever opened such a copy — the integrity check below,
    // the agent, a person with sqlite3 — left a `-wal` and a `-shm` next to it, and a reader
    // that cannot write could not remove them. So the copy is put in rollback-journal mode
    // before it is closed: a file that needs no companions and gets none. A store restored from
    // it is put back in WAL by the migrator when the hub opens it.
    //
    // The copy is the store as of one moment while others write: the backup reads through the
    // source connection's snapshot (every page in one step), so it holds everything committed
    // before the call and nothing half-written after it.
    public void BackupTo(string target)
    {
        target = System.IO.Path.GetFullPath(target);
        if (File.Exists(target))
        {
            throw new IOException($"{target} already exists");
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        using (var source = Connect())
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ToString()))
        {
            destination.Open();
            CopyInto(source, destination);
            using var mode = destination.CreateCommand();
            mode.CommandText = "PRAGMA journal_mode = DELETE";
            var set = Convert.ToString(mode.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (!string.Equals(set, "delete", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"the copy of the store stayed in journal mode {set}");
            }
        }
        var verdict = IntegrityCheck(target);
        if (verdict != IntegrityOk)
        {
            File.Delete(target);
            throw new IOException($"the copy of the store did not pass integrity_check: {verdict}");
        }
        foreach (var suffix in BesideAStore)
        {
            if (File.Exists(target + suffix))
            {
                throw new IOException($"{target + suffix} was left beside the copy");
            }
        }
    }

    // What SQLite keeps beside a store in WAL mode (and its rollback journal).
    public static readonly IReadOnlyList<string> BesideAStore = ["-wal", "-shm", "-journal"];

    public const string IntegrityOk = "ok";

    // `PRAGMA integrity_check` of a store file, read-only: "ok", or SQLite's first complaint. A
    // file that is no database at all is a complaint too, not an exception.
    public static string IntegrityCheck(string path)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check";
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "no answer";
        }
        catch (SqliteException error)
        {
            return error.Message;
        }
    }

    // A takeover (P5-12): the hub's own identity is replaced in one transaction — a new deviceId,
    // its numbering from 0, a new signing key. This instance still holds the old identity; the
    // caller opens the store again.
    public void ReplaceIdentity(string deviceId, byte[] pkcs8PrivateKey)
    {
        Ulids.Require(deviceId, "deviceId");
        Transact(writer =>
        {
            MetaPut(writer.Connection, writer.Transaction, MetaHubDeviceId, deviceId);
            MetaPut(writer.Connection, writer.Transaction, MetaHubDeviceSeq, "0");
            MetaPut(writer.Connection, writer.Transaction, MetaHubSigningKey, Convert.ToBase64String(pkcs8PrivateKey));
        });
    }

    // --- plumbing ---------------------------------------------------------------------------

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static void Tenant(SqliteParameterCollection parameters, string associationId)
    {
        parameters.AddWithValue("@association_id", Ulids.Require(associationId, "associationId"));
    }

    private IReadOnlyList<JsonObject> Query(string sql, Action<SqliteParameterCollection> bind)
    {
        using var connection = Connect();
        return Query(connection, null, sql, bind);
    }

    private JsonObject? QueryOne(string sql, Action<SqliteParameterCollection> bind)
    {
        using var connection = Connect();
        return QueryOne(connection, null, sql, bind);
    }

    private static IReadOnlyList<JsonObject> Query(SqliteConnection connection, SqliteTransaction? transaction, string sql, Action<SqliteParameterCollection> bind)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        bind(command.Parameters);
        var result = new List<JsonObject>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            result.Add(Fields.ParseObject(rows.GetString(0)));
        }
        return result;
    }

    private static JsonObject? QueryOne(SqliteConnection connection, SqliteTransaction? transaction, string sql, Action<SqliteParameterCollection> bind)
    {
        var text = Scalar(connection, transaction, sql, bind);
        return text is null ? null : Fields.ParseObject(text);
    }

    private static string? Scalar(SqliteConnection connection, SqliteTransaction? transaction, string sql, Action<SqliteParameterCollection> bind)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        bind(command.Parameters);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    // A statement that writes. The transaction is not optional (P5-26): there is no write
    // outside one, and the only transactions are Transact's and the opener's.
    private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, Action<SqliteParameterCollection> bind)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        bind(command.Parameters);
        return command.ExecuteNonQuery();
    }

    private static string? MetaGet(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        return Scalar(connection, transaction, Sql.MetaGet, p => p.AddWithValue("@key", key));
    }

    private static void MetaPut(SqliteConnection connection, SqliteTransaction transaction, string key, string value)
    {
        Execute(connection, transaction, Sql.MetaPut, p =>
        {
            p.AddWithValue("@key", key);
            p.AddWithValue("@value", value);
        });
    }

    private static object Nullable(string? value)
    {
        return value is null ? DBNull.Value : value;
    }

    // The writes of one transaction. Every object is validated against the schema before its
    // statement runs; a failure throws ValidationError and the statement never runs. The
    // auth-side writes of the same transaction are in SqliteStore.Auth.cs.
    public sealed partial class Writer
    {
        private readonly SqliteStore store;
        private readonly SqliteConnection connection;
        private readonly SqliteTransaction transaction;

        internal Writer(SqliteStore store, SqliteConnection connection, SqliteTransaction transaction)
        {
            this.store = store;
            this.connection = connection;
            this.transaction = transaction;
        }

        // The schema check alone; throws ValidationError.
        public void Validate(SchemaShape shape, JsonObject value)
        {
            store.Validator.Assert(shape, value);
        }

        // Whether the store already holds this very entry: the same id and the same content,
        // signature included, compared in canonical form (P5-17). Such an entry is `known`
        // before anybody judges it — nothing about it can be new, its signature least of all.
        public bool HoldsSame(string associationId, JsonObject entry)
        {
            var id = Fields.String(entry, "id");
            if (id is null || !Ulids.IsValid(id))
            {
                return false;
            }
            var held = QueryOne(connection, transaction, Sql.EntryById, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
            });
            return held is not null && Merge.Jcs.Serialize(held) == Merge.Jcs.Serialize(entry);
        }

        // Appends one entry as it is: ids, deviceSeq and timestamps are kept, nothing is
        // assigned. The outcome says whether it was stored, already held, or refused.
        public EntryOutcome AppendEntry(string associationId, JsonObject entry)
        {
            store.Validator.Assert(SchemaShape.JournalEntry, entry);
            var parsed = Journal.Entry.From(entry);

            var held = Scalar(connection, transaction, Sql.EntryById, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", parsed.Id);
            });
            if (held is not null)
            {
                return EntryOutcome.Known;
            }
            if (parsed.Type == EntryTypes.MessageIn && parsed.Transport == Transports.Mesh && parsed.DedupeKey is not null)
            {
                var duplicate = Scalar(connection, transaction, Sql.EntryByDedupeKey, p =>
                {
                    Tenant(p, associationId);
                    p.AddWithValue("@dedupe_key", parsed.DedupeKey);
                });
                if (duplicate is not null)
                {
                    return EntryOutcome.Known;
                }
            }
            var sameSeq = Scalar(connection, transaction, Sql.EntryByDeviceSeq, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@device_id", parsed.DeviceId);
                p.AddWithValue("@device_seq", parsed.DeviceSeq);
            });
            if (sameSeq is not null)
            {
                return EntryOutcome.DeviceSeqConflict;
            }
            var incident = Scalar(connection, transaction, Sql.IncidentExists, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", parsed.IncidentId);
            });
            if (incident is null)
            {
                return EntryOutcome.UnknownIncident;
            }

            Execute(connection, transaction, Sql.EntryInsert, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", parsed.Id);
                p.AddWithValue("@device_id", parsed.DeviceId);
                p.AddWithValue("@device_seq", parsed.DeviceSeq);
                p.AddWithValue("@incident_id", parsed.IncidentId);
                p.AddWithValue("@type", parsed.Type);
                p.AddWithValue("@timestamp", Timestamps.Sortable(parsed.Timestamp));
                p.AddWithValue("@refers_to", Nullable(parsed.RefersTo));
                p.AddWithValue("@counterparty_id", Nullable(parsed.CounterpartyId));
                p.AddWithValue("@dedupe_key", Nullable(parsed.DedupeKey));
                p.AddWithValue("@json", Fields.Serialize(entry));
            });
            return EntryOutcome.Accepted;
        }

        // The newest-updatedAt rule for an incident; a version that flips `drill` is refused.
        public UpsertOutcome UpsertIncident(string associationId, JsonObject incident)
        {
            store.Validator.Assert(SchemaShape.Incident, incident);
            var id = Fields.RequireString(incident, "id");
            var held = QueryOne(connection, transaction, Sql.IncidentById, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
            });
            if (held is not null)
            {
                if ((Fields.Boolean(held, "drill") ?? false) != (Fields.Boolean(incident, "drill") ?? false))
                {
                    return UpsertOutcome.DrillChanged;
                }
                if (!Merge.NewestWins.Replaces(incident, held))
                {
                    return UpsertOutcome.Known;
                }
            }
            WriteIncident(associationId, incident);
            return UpsertOutcome.Accepted;
        }

        // A client's write of an incident (sync-protocol.md, "Incidents, the register and the
        // devices", P5-02): the client's updatedAt is not asked. Content the hub already holds
        // is Known and the held stamp stays; anything else is the association's newest version
        // and is stored under the hub's own stamp. `Stored` is what the hub holds afterwards
        // (null when the version was refused).
        public StampedUpsert IngestIncident(string associationId, JsonObject incident, DateTimeOffset now)
        {
            store.Validator.Assert(SchemaShape.Incident, incident);
            var id = Fields.RequireString(incident, "id");
            var held = QueryOne(connection, transaction, Sql.IncidentById, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
            });
            if (held is not null)
            {
                if ((Fields.Boolean(held, "drill") ?? false) != (Fields.Boolean(incident, "drill") ?? false))
                {
                    return new StampedUpsert(UpsertOutcome.DrillChanged, null);
                }
                if (SameContent(incident, held))
                {
                    return new StampedUpsert(UpsertOutcome.Known, held);
                }
            }
            var stamped = Stamp(incident, held, now);
            WriteIncident(associationId, stamped);
            return new StampedUpsert(UpsertOutcome.Accepted, stamped);
        }

        // The same for a register entry.
        public StampedUpsert IngestRegisterEntry(string associationId, JsonObject entry, DateTimeOffset now)
        {
            store.Validator.Assert(SchemaShape.RegisterEntry, entry);
            var id = Fields.RequireString(entry, "id");
            var held = QueryOne(connection, transaction, Sql.RegisterById, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
            });
            if (held is not null && SameContent(entry, held))
            {
                return new StampedUpsert(UpsertOutcome.Known, held);
            }
            var stamped = Stamp(entry, held, now);
            WriteRegisterEntry(associationId, stamped);
            return new StampedUpsert(UpsertOutcome.Accepted, stamped);
        }

        // Whether two versions say the same thing: everything but updatedAt, compared in
        // canonical form so that member order and number spelling do not count.
        private static bool SameContent(JsonObject a, JsonObject b)
        {
            var left = Fields.Clone(a);
            var right = Fields.Clone(b);
            left.Remove("updatedAt");
            right.Remove("updatedAt");
            return Merge.Jcs.Serialize(left) == Merge.Jcs.Serialize(right);
        }

        // A copy under the hub's stamp: the hub's clock, and never at or before the stamp of the
        // version it replaces (one millisecond after it when the clock is not ahead), so the
        // new version is the newest on every hub that held the old one.
        private static JsonObject Stamp(JsonObject value, JsonObject? held, DateTimeOffset now)
        {
            var at = Timestamps.Parse(Timestamps.Wire(now));
            if (held is not null)
            {
                var heldAt = Timestamps.Parse(Fields.RequireString(held, "updatedAt"));
                if (at <= heldAt)
                {
                    at = Timestamps.Parse(Timestamps.Wire(heldAt)).AddMilliseconds(1);
                }
            }
            var stamped = Fields.Clone(value);
            stamped["updatedAt"] = Timestamps.Wire(at);
            return stamped;
        }

        private void WriteIncident(string associationId, JsonObject incident)
        {
            var id = Fields.RequireString(incident, "id");
            Execute(connection, transaction, Sql.IncidentUpsert, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
                p.AddWithValue("@updated_at", Timestamps.Sortable(Fields.RequireString(incident, "updatedAt")));
                p.AddWithValue("@drill", (Fields.Boolean(incident, "drill") ?? false) ? 1 : 0);
                p.AddWithValue("@json", Fields.Serialize(incident));
            });
        }

        // The newest-updatedAt rule for a register entry.
        public UpsertOutcome UpsertRegisterEntry(string associationId, JsonObject entry)
        {
            store.Validator.Assert(SchemaShape.RegisterEntry, entry);
            var id = Fields.RequireString(entry, "id");
            var held = QueryOne(connection, transaction, Sql.RegisterById, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
            });
            if (held is not null && !Merge.NewestWins.Replaces(entry, held))
            {
                return UpsertOutcome.Known;
            }
            WriteRegisterEntry(associationId, entry);
            return UpsertOutcome.Accepted;
        }

        private void WriteRegisterEntry(string associationId, JsonObject entry)
        {
            var id = Fields.RequireString(entry, "id");
            Execute(connection, transaction, Sql.RegisterUpsert, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@id", id);
                p.AddWithValue("@public_key", Nullable(Fields.String(entry, "publicKey")));
                p.AddWithValue("@street", Nullable(Fields.String(entry, "street")));
                p.AddWithValue("@updated_at", Timestamps.Sortable(Fields.RequireString(entry, "updatedAt")));
                p.AddWithValue("@json", Fields.Serialize(entry));
            });
        }

        // See SqliteStore.AppendHubEntry.
        public JsonObject AppendHubEntry(string associationId, JsonObject draft)
        {
            var entry = Fields.Clone(draft);
            var dedupeKey = Fields.String(entry, "dedupeKey");
            if (Fields.String(entry, "type") == EntryTypes.MessageIn && Fields.String(entry, "transport") == Transports.Mesh && dedupeKey is not null)
            {
                var duplicate = QueryOne(connection, transaction, Sql.EntryByDedupeKey, p =>
                {
                    Tenant(p, associationId);
                    p.AddWithValue("@dedupe_key", dedupeKey);
                });
                if (duplicate is not null)
                {
                    return duplicate;
                }
            }
            var seq = long.Parse(MetaGet(connection, transaction, MetaHubDeviceSeq) ?? "0", CultureInfo.InvariantCulture) + 1;
            entry["id"] = NextHubEntryId(associationId);
            entry["deviceId"] = store.Identity.DeviceId;
            entry["deviceSeq"] = seq;
            entry.Remove(Signing.SignatureField);
            entry[Signing.SignatureField] = store.SignOwnEntry(entry);
            var outcome = AppendEntry(associationId, entry);
            if (outcome != EntryOutcome.Accepted)
            {
                throw new InvalidOperationException($"the hub's own entry was not stored: {outcome}");
            }
            MetaPut(connection, transaction, MetaHubDeviceSeq, seq.ToString(CultureInfo.InvariantCulture));
            return entry;
        }

        // The id of the hub's next own entry: a fresh ULID when it sorts above the hub's newest
        // entry in the association, else the id one above that one, so the hub's ids ascend with
        // its deviceSeq (P5-37). A fresh ULID is its millisecond and 80 random bits; on a disk
        // that commits in under a millisecond (GitHub's runner, a tmpfs) two entries of one
        // millisecond came out in either order, about one pair in three once the code is warm.
        // The same rule as the audit log's ids (NextAuditId, P5-24).
        private string NextHubEntryId(string associationId)
        {
            var fresh = Ulids.New();
            var newest = Scalar(connection, transaction, Sql.EntryNewestOfDevice, p =>
            {
                Tenant(p, associationId);
                p.AddWithValue("@device_id", store.Identity.DeviceId);
            });
            return newest is null || string.CompareOrdinal(fresh, newest) > 0 ? fresh : Ulids.After(newest);
        }
    }
}
