using System.Reflection;
using System.Text.RegularExpressions;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Store;
using Xunit;

namespace BCentral.Hub.Tests;

// Tenancy from the first migration: association_id on every tenant table, in every statement,
// and a store asked for tenant A never shows a row of tenant B.
public sealed class TenancyTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void A_store_read_for_tenant_A_never_returns_a_row_of_B()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());

        var store = temp.Store;
        var b = Fixtures.OtherTenant;
        Assert.Empty(store.AllEntries(b));
        Assert.Empty(store.AllIncidents(b));
        Assert.Empty(store.AllRegisterEntries(b));
        Assert.Null(store.Entry(b, Fixtures.W.Order1));
        Assert.Null(store.Incident(b, Fixtures.Incident));
        Assert.Null(store.RegisterEntry(b, Fixtures.Hans));
        Assert.Empty(store.EntriesForIncident(b, Fixtures.Incident));
        Assert.Empty(store.EntriesReferringTo(b, Fixtures.W.Order1));
        Assert.Empty(store.EntriesForCounterparty(b, Fixtures.Hans));
        Assert.Empty(store.EntriesByType(b, "note"));
        Assert.Null(store.EntryByDedupeKey(b, "96eb13e39b770beb8a2d8f53f1eaa3f3bb44db2eafe651431575a8089ef16862"));
        Assert.Null(store.Since(b, Fixtures.Device, 0, 10));
        Assert.Empty(store.RegisterSince(b, null, 10).Items);
        Assert.Empty(store.IncidentsSince(b, null, 10).Items);
        Assert.Empty(store.RegisterEntriesByPublicKey(b, "7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a"));
        Assert.Empty(store.RegisterEntriesByStreet(b, "Nørregade"));
        var summary = store.Summary(b);
        Assert.Empty(summary.Devices);
        Assert.Null(summary.IncidentsUpdatedAt);
        Assert.Null(summary.RegisterUpdatedAt);

        // And A still has everything.
        Assert.Equal(13, store.AllEntries(Fixtures.Tenant).Count);
    }

    [Fact]
    public void The_same_ids_in_two_tenants_are_two_sets_of_rows_that_never_meet()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        // B offers the same envelope: nothing of A's is known to B (not the ids, not the
        // deviceSeq run, not the dedupe keys), so B gets its own copy and A is untouched.
        var result = Union.Import(temp.Store, Fixtures.OtherTenant, Fixtures.Walkthrough());
        Assert.Equal(15, result.Accepted);
        Assert.Equal(0, result.Known);
        Assert.Empty(result.Rejected);
        Assert.Equal(13, temp.Store.AllEntries(Fixtures.OtherTenant).Count);
        Assert.Equal(13, temp.Store.AllEntries(Fixtures.Tenant).Count);

        // An edit in B's register does not reach A's.
        var hans = temp.Store.RegisterEntry(Fixtures.OtherTenant, Fixtures.Hans)!;
        hans["street"] = "Søndergade";
        hans["updatedAt"] = "2026-10-28T18:10:00Z";
        Assert.Equal(UpsertOutcome.Accepted, temp.Store.Transact(w => w.UpsertRegisterEntry(Fixtures.OtherTenant, hans)));
        Assert.Equal("Nørregade", Fields.String(temp.Store.RegisterEntry(Fixtures.Tenant, Fixtures.Hans)!, "street"));
        Assert.Equal("Søndergade", Fields.String(temp.Store.RegisterEntry(Fixtures.OtherTenant, Fixtures.Hans)!, "street"));
    }

    [Fact]
    public void An_association_id_that_is_not_a_ulid_is_refused()
    {
        Assert.Throws<ArgumentException>(() => temp.Store.AllEntries("gvf"));
        Assert.Throws<ArgumentException>(() => temp.Store.Summary(""));
    }

    [Fact]
    public void Every_statement_on_a_tenant_table_names_the_tenant()
    {
        var statements = typeof(Sql)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (f.Name, Sql: (string)f.GetRawConstantValue()!))
            .ToList();
        Assert.NotEmpty(statements);
        // The hub-wide lookups are exactly the ones named: a device by id (login names no
        // tenant), the recent codes and the wrong-guess count (enrol names no tenant), the
        // peers' origins (CORS). Each is a SELECT that returns the tenant, or the guess counter.
        Assert.Equal(new[] { "DeviceByIdAnyTenant", "InvitationsRecentAnyTenant", "InvitationsCountWrongGuessAnyTenant", "PeerUrlsAnyTenant" }, Sql.HubWideStatements);
        foreach (var (name, sql) in statements)
        {
            var touchesTenantTable = Sql.TenantTables.Any(table => Regex.IsMatch(sql, $@"\b{table}\b", RegexOptions.IgnoreCase));
            if (!touchesTenantTable)
            {
                continue;
            }
            if (Sql.HubWideStatements.Contains(name))
            {
                Assert.True(sql.StartsWith("SELECT association_id", StringComparison.Ordinal) || sql.StartsWith("SELECT url FROM peers", StringComparison.Ordinal) || name == "InvitationsCountWrongGuessAnyTenant",
                    $"Sql.{name} is hub-wide but does not select the tenant:\n{sql}");
                continue;
            }
            Assert.True(sql.Contains("association_id = @association_id", StringComparison.Ordinal) || sql.Contains("association_id, ", StringComparison.Ordinal) && sql.Contains("@association_id", StringComparison.Ordinal),
                $"Sql.{name} touches a tenant table without filtering on association_id:\n{sql}");
        }
    }

    [Fact]
    public void The_migrations_put_association_id_on_every_tenant_table()
    {
        var migrations = Migrator.All();
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, migrations.Select(m => m.Version));
        var all = string.Join("\n", migrations.Select(m => m.Sql));
        foreach (var table in Sql.TenantTables)
        {
            var match = Regex.Match(all, $@"CREATE TABLE {table} \((.*?)\);", RegexOptions.Singleline);
            Assert.True(match.Success, $"no CREATE TABLE {table}");
            Assert.Contains("association_id TEXT NOT NULL", match.Groups[1].Value, StringComparison.Ordinal);
            Assert.Contains("PRIMARY KEY (association_id", match.Groups[1].Value, StringComparison.Ordinal);
        }
        Assert.Contains("UNIQUE (association_id, device_id, device_seq)", all, StringComparison.Ordinal);
    }
}
