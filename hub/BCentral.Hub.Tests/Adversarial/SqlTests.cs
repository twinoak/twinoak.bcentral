using System.Reflection;
using System.Text.RegularExpressions;
using BCentral.Hub.Core.Store;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "SQL": the tenant tables are read off the migrations themselves — not off
// the list the store keeps — and every statement in the store that names one carries the tenant.
public sealed class SqlTests
{
    // Every table the migrations create; a tenant table is one with an association_id column.
    private static (IReadOnlyList<string> All, IReadOnlyList<string> Tenant) TablesFromMigrations()
    {
        var sql = string.Join("\n", Migrator.All().Select(m => m.Sql));
        var all = new List<string>();
        var tenant = new List<string>();
        foreach (Match match in Regex.Matches(sql, @"CREATE TABLE (?:IF NOT EXISTS )?(\w+)\s*\((.*?)\);", RegexOptions.Singleline))
        {
            var name = match.Groups[1].Value;
            all.Add(name);
            if (Regex.IsMatch(match.Groups[2].Value, @"\bassociation_id TEXT NOT NULL\b"))
            {
                tenant.Add(name);
            }
        }
        return (all, tenant);
    }

    private static IReadOnlyList<(string Name, string Sql)> Statements()
    {
        return typeof(Sql)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (f.Name, (string)f.GetRawConstantValue()!))
            .ToList();
    }

    [Fact]
    public void The_migrations_create_tenant_tables_that_the_store_s_own_list_names_exactly()
    {
        var (all, tenant) = TablesFromMigrations();
        Assert.Equal(3, Migrator.All().Count);
        Assert.NotEmpty(tenant);
        // meta and schema_migrations are the hub's own; everything else belongs to a tenant.
        Assert.Equal(new[] { "meta" }, all.Except(tenant).Except(["schema_migrations"]).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(tenant.OrderBy(n => n, StringComparer.Ordinal), Sql.TenantTables.OrderBy(n => n, StringComparer.Ordinal));
        // Each tenant table keys on the tenant.
        var sql = string.Join("\n", Migrator.All().Select(m => m.Sql));
        foreach (var table in tenant)
        {
            var body = Regex.Match(sql, $@"CREATE TABLE {table}\s*\((.*?)\);", RegexOptions.Singleline).Groups[1].Value;
            Assert.Contains("PRIMARY KEY (association_id", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_statement_in_the_store_that_names_a_tenant_table_contains_association_id()
    {
        var (_, tenant) = TablesFromMigrations();
        var statements = Statements();
        Assert.True(statements.Count >= 60, $"{statements.Count} statements");
        var onTenantTables = 0;
        foreach (var (name, sql) in statements)
        {
            var named = tenant.Where(table => Regex.IsMatch(sql, $@"\b{table}\b", RegexOptions.IgnoreCase)).ToList();
            if (named.Count == 0)
            {
                continue;
            }
            onTenantTables++;
            if (Sql.HubWideStatements.Contains(name))
            {
                // The four statements that cannot name a tenant because the request names none
                // (P4-03): a device by id (a login), the recent codes and the hub-wide wrong-guess
                // counter (an enrolment), the peers' origins (CORS). Each either returns the
                // tenant for the caller to go on with, or counts a guess against every open code
                // — never a read of one tenant's data. docs/threat-model.md names them.
                Assert.True(
                    sql.StartsWith("SELECT association_id", StringComparison.Ordinal)
                    || sql.StartsWith("SELECT url FROM peers", StringComparison.Ordinal)
                    || sql.StartsWith("UPDATE invitations SET wrong_guesses", StringComparison.Ordinal),
                    $"Sql.{name} is hub-wide and reads tenant data:\n{sql}");
                continue;
            }
            Assert.True(sql.Contains("association_id", StringComparison.Ordinal), $"Sql.{name} names {string.Join(", ", named)} without association_id:\n{sql}");
            Assert.True(sql.Contains("@association_id", StringComparison.Ordinal), $"Sql.{name} names {string.Join(", ", named)} without the @association_id parameter:\n{sql}");
            // A DELETE or UPDATE must filter on the tenant in its WHERE, not only name it.
            if (sql.TrimStart().StartsWith("DELETE", StringComparison.Ordinal) || sql.TrimStart().StartsWith("UPDATE", StringComparison.Ordinal))
            {
                Assert.Matches(@"WHERE\s[\s\S]*association_id = @association_id", sql);
            }
        }
        Assert.True(onTenantTables >= 50, $"{onTenantTables} statements on tenant tables");
        Assert.Equal(4, Sql.HubWideStatements.Count);
    }

    [Fact]
    public void No_SQL_outside_the_statement_file_names_a_tenant_table()
    {
        // The store's sources, found from the contract directory beside hub/.
        var core = Path.Combine(Path.GetDirectoryName(Fixtures.ContractDirectory)!, "hub", "BCentral.Hub.Core");
        Assert.True(Directory.Exists(core), core);
        var (_, tenant) = TablesFromMigrations();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(core, file).Replace('\\', '/');
            if (relative.EndsWith("Store/Sql.cs", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal))
            {
                continue;
            }
            var text = File.ReadAllText(file);
            foreach (Match literal in Regex.Matches(text, "\"(?:[^\"\\\\]|\\\\.)*\"|\"\"\"[\\s\\S]*?\"\"\""))
            {
                var value = literal.Value;
                if (!Regex.IsMatch(value, @"\b(SELECT|INSERT INTO|UPDATE|DELETE FROM)\b"))
                {
                    continue;
                }
                foreach (var table in tenant)
                {
                    if (Regex.IsMatch(value, $@"\b{table}\b"))
                    {
                        offenders.Add($"{relative}: {value}");
                    }
                }
            }
        }
        Assert.Empty(offenders);
    }
}
