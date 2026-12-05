using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BCentral.Hub.Core.Store;

// Applies the numbered scripts under Store/Migrations/ (embedded in the assembly) that the
// database has not seen, in file-name order, each in its own transaction, and records them in
// schema_migrations. Idempotent: a second run applies nothing.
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

    // Returns the names of the migrations applied by this call.
    public static IReadOnlyList<string> Apply(SqliteConnection connection)
    {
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
