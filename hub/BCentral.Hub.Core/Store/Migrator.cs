using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BCentral.Hub.Core.Store;

// Applies the numbered scripts under Store/Migrations/ (embedded in the assembly) that the
// database has not seen, in file-name order, all in one BEGIN IMMEDIATE transaction, and records
// them in schema_migrations. Idempotent: a second run applies nothing. A store that has seen a migration
// this build does not know — one a newer version wrote — is refused before anything is written
// (P5-11): an older hub never opens, and never changes, a newer store.
public static class Migrator
{
    private const string ResourcePrefix = "BCentral.Hub.Core.Store.Migrations.";

    public sealed record Migration(int Version, string Name, string Sql);

    public static IReadOnlyList<Migration> All()
    {
        var assembly = typeof(Migrator).Assembly;
        var migrations = new List<Migration>();
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !resource.EndsWith(".sql", StringComparison.Ordinal))
            {
                continue;
            }
            var name = resource[ResourcePrefix.Length..^4];
            var versionText = name[..name.IndexOf('_')];
            var version = int.Parse(versionText, CultureInfo.InvariantCulture);
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            migrations.Add(new Migration(version, name, reader.ReadToEnd()));
        }
        return migrations.OrderBy(m => m.Version).ToList();
    }

    // The highest migration this build knows: the store schema version (what box/build.sh writes
    // into an update's manifest as schemaVersion).
    public static int SchemaVersion()
    {
        return All().Max(migration => migration.Version);
    }

    // The highest migration the store has recorded and its name; null for a store without the
    // table (a new file). Reads only.
    public static (int Version, string Name)? StoreVersion(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using (var exists = connection.CreateCommand())
        {
            exists.Transaction = transaction;
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations'";
            if (exists.ExecuteScalar() is null)
            {
                return null;
            }
        }
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT version, name FROM schema_migrations ORDER BY version DESC LIMIT 1";
        using var rows = read.ExecuteReader();
        return rows.Read() ? (rows.GetInt32(0), rows.GetString(1)) : null;
    }

    // How long an opener waits for another one's migration before it gives up (P5-17). SQLite
    // answers "busy" at once; Microsoft.Data.Sqlite asks again until the command's timeout.
    public const int BusyTimeoutSeconds = 30;

    // Returns the names of the migrations applied by this call.
    //
    // Two processes may open a brand-new store at the same moment — the hub and a CLI command,
    // and the container's health check runs one (P5-09: `UNIQUE constraint failed:
    // schema_migrations.version`, seen once). So everything that writes runs in one BEGIN
    // IMMEDIATE transaction, which only one connection holds at a time, and what the store has
    // seen is read inside it: the opener that comes second waits (up to BusyTimeoutSeconds),
    // finds the schema current and goes on.
    public static IReadOnlyList<string> Apply(SqliteConnection connection)
    {
        if (connection.DefaultTimeout < BusyTimeoutSeconds)
        {
            connection.DefaultTimeout = BusyTimeoutSeconds;
        }
        // Before the first statement that could write: is this store ours to open?
        var known = SchemaVersion();
        if (StoreVersion(connection) is { } stored && stored.Version > known)
        {
            throw new StoreTooNewException(stored.Version, stored.Name, known);
        }
        Execute(connection, null, "PRAGMA journal_mode = WAL");

        var done = new List<string>();
        using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.Serializable, deferred: false);
        // Again, now that nobody else can write: another opener may have been a newer build.
        if (StoreVersion(connection, transaction) is { } current && current.Version > known)
        {
            throw new StoreTooNewException(current.Version, current.Name, known);
        }
        Execute(connection, transaction, "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");
        var applied = new HashSet<int>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT version FROM schema_migrations";
            using var rows = read.ExecuteReader();
            while (rows.Read())
            {
                applied.Add(rows.GetInt32(0));
            }
        }
        foreach (var migration in All())
        {
            if (applied.Contains(migration.Version))
            {
                continue;
            }
            Execute(connection, transaction, migration.Sql);
            using (var record = connection.CreateCommand())
            {
                record.Transaction = transaction;
                record.CommandText = "INSERT INTO schema_migrations (version, name, applied_at) VALUES (@version, @name, @applied_at)";
                record.Parameters.AddWithValue("@version", migration.Version);
                record.Parameters.AddWithValue("@name", migration.Name);
                record.Parameters.AddWithValue("@applied_at", Journal.Timestamps.Wire(DateTimeOffset.UtcNow));
                record.ExecuteNonQuery();
            }
            done.Add(migration.Name);
        }
        transaction.Commit();
        return done;
    }

    public static IReadOnlyList<string> Applied(SqliteConnection connection)
    {
        var names = new List<string>();
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT name FROM schema_migrations ORDER BY version";
        using var rows = read.ExecuteReader();
        while (rows.Read())
        {
            names.Add(rows.GetString(0));
        }
        return names;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

// The store was written by a newer version of the hub than this one. An InvalidOperationException,
// so the CLI prints the message and exits 1 and `serve` fails at start-up — /healthz never
// answers, which is what ends a rollback's trial boot on a box (box/bin/box-update-commit).
public sealed class StoreTooNewException : InvalidOperationException
{
    public StoreTooNewException(int storeVersion, string storeMigration, int knownVersion)
        : base($"This store is at schema version {storeVersion} ({storeMigration}); this hub knows schema version {knownVersion}. "
            + "The store was written by a newer version of BCentral and an older one does not open it: nothing was changed. "
            + "Run the newer version, or restore a backup taken before the update.")
    {
        StoreVersion = storeVersion;
        KnownVersion = knownVersion;
    }

    public int StoreVersion { get; }
    public int KnownVersion { get; }
}
