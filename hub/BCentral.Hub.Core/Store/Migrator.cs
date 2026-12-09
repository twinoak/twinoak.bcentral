using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BCentral.Hub.Core.Store;

// Applies the numbered scripts under Store/Migrations/ (embedded in the assembly) that the
// database has not seen, in file-name order, each in its own transaction, and records them in
// schema_migrations. Idempotent: a second run applies nothing. A store that has seen a migration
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
    public static (int Version, string Name)? StoreVersion(SqliteConnection connection)
    {
        using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations'";
            if (exists.ExecuteScalar() is null)
            {
                return null;
            }
        }
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT version, name FROM schema_migrations ORDER BY version DESC LIMIT 1";
        using var rows = read.ExecuteReader();
        return rows.Read() ? (rows.GetInt32(0), rows.GetString(1)) : null;
    }

    // Returns the names of the migrations applied by this call.
    public static IReadOnlyList<string> Apply(SqliteConnection connection)
    {
        // Before the first statement that could write: is this store ours to open?
        var known = SchemaVersion();
        if (StoreVersion(connection) is { } stored && stored.Version > known)
        {
            throw new StoreTooNewException(stored.Version, stored.Name, known);
        }
        Execute(connection, "PRAGMA journal_mode = WAL");
        Execute(connection, "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL)");

        var applied = new HashSet<int>();
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT version FROM schema_migrations";
            using var rows = read.ExecuteReader();
            while (rows.Read())
            {
                applied.Add(rows.GetInt32(0));
            }
        }

        var done = new List<string>();
        foreach (var migration in All())
        {
            if (applied.Contains(migration.Version))
            {
                continue;
            }
            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = migration.Sql;
                command.ExecuteNonQuery();
            }
            using (var record = connection.CreateCommand())
            {
                record.Transaction = transaction;
                record.CommandText = "INSERT INTO schema_migrations (version, name, applied_at) VALUES (@version, @name, @applied_at)";
                record.Parameters.AddWithValue("@version", migration.Version);
                record.Parameters.AddWithValue("@name", migration.Name);
                record.Parameters.AddWithValue("@applied_at", Journal.Timestamps.Wire(DateTimeOffset.UtcNow));
                record.ExecuteNonQuery();
            }
            transaction.Commit();
            done.Add(migration.Name);
        }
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

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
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
