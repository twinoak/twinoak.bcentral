using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BCentral.Hub.Tests;

// The store's own behaviour: migrations, identity, the hub's own entries, backup.
public sealed class StoreTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void Migrations_apply_once_and_WAL_is_on()
    {
        using var connection = new SqliteConnection($"Data Source={temp.Store.Path}");
        connection.Open();
        Assert.Equal(["0001_initial", "0002_auth_events", "0003_signatures", "0004_last_heard_index", "0005_invitation_for_device"], Migrator.Applied(connection));
        Assert.Empty(Migrator.Apply(connection));
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", command.ExecuteScalar());
    }

    // P5-11: an older hub never opens a newer store, and never changes it. The newer store is
    // this one with a migration from the future recorded, closed so that the file is all of it.
    [Fact]
    public void A_store_a_newer_hub_wrote_is_refused_with_a_clear_error_and_not_one_byte_changed()
    {
        var path = temp.Store.Path;
        var future = Migrator.SchemaVersion() + 1;
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var record = connection.CreateCommand();
            record.CommandText = "INSERT INTO schema_migrations (version, name, applied_at) VALUES (@version, '0006_from_the_future', '2027-01-01T00:00:00Z')";
            record.Parameters.AddWithValue("@version", future);
            record.ExecuteNonQuery();
            using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            checkpoint.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var before = File.ReadAllBytes(path);

        var refused = Assert.Throws<StoreTooNewException>(() => SqliteStore.Open(path, Fixtures.Validator));
        Assert.Equal(future, refused.StoreVersion);
        Assert.Equal(Migrator.SchemaVersion(), refused.KnownVersion);
        Assert.Contains($"schema version {future} (0006_from_the_future)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("nothing was changed", refused.Message, StringComparison.Ordinal);

        // The command line: the message on stderr, exit 1, nothing on stdout.
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.Equal(1, Cli.Run(["identity", "--data", temp.Directory, "--contract", Fixtures.ContractDirectory], stdout, stderr, new StringReader("")));
        Assert.Equal("", stdout.ToString());
        Assert.Contains("written by a newer version of BCentral", stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, Cli.Run(["backup", "--data", temp.Directory, "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader("")));
        Assert.False(Directory.Exists(Path.Combine(temp.Directory, "backups")));

        SqliteConnection.ClearAllPools();
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + "-wal") && new FileInfo(path + "-wal").Length > 0);
    }

    [Fact]
    public void The_hub_mints_its_deviceId_once_and_keeps_it()
    {
        var first = temp.Store.Identity.DeviceId;
        Assert.True(Ulids.IsValid(first));
        var reopened = temp.Reopen();
        Assert.Equal(first, reopened.Identity.DeviceId);
        using var other = new TempStore();
        Assert.NotEqual(first, other.Store.Identity.DeviceId);
    }

    [Fact]
    public void The_hubs_own_entries_get_a_gap_free_deviceSeq_that_survives_a_restart()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var store = temp.Store;
        Assert.Equal(0, store.HubDeviceSeq());

        var first = store.AppendHubEntry(Fixtures.Tenant, Draft(EntryTypes.Note, e => e["text"] = "first"));
        var second = store.AppendHubEntry(Fixtures.Tenant, Draft(EntryTypes.Note, e => e["text"] = "second"));
        Assert.Equal(store.Identity.DeviceId, Fields.String(first, "deviceId"));
        Assert.Equal(1, Fields.Integer(first, "deviceSeq"));
        Assert.Equal(2, Fields.Integer(second, "deviceSeq"));
        Assert.True(Ulids.IsValid(Fields.String(first, "id")));
        Assert.True(string.CompareOrdinal(Fields.String(first, "id"), Fields.String(second, "id")) < 0);

        var reopened = temp.Reopen();
        var third = reopened.AppendHubEntry(Fixtures.Tenant, Draft(EntryTypes.Note, e => e["text"] = "third"));
        Assert.Equal(3, Fields.Integer(third, "deviceSeq"));
        Assert.Equal(3, reopened.HubDeviceSeq());

        var summary = reopened.Summary(Fixtures.Tenant);
        Assert.Equal(3, summary.Devices.Single(d => d.DeviceId == store.Identity.DeviceId).MaxSeq);
        var page = reopened.Since(Fixtures.Tenant, store.Identity.DeviceId, 0, 10)!;
        Assert.Equal(["first", "second", "third"], page.Entries.Select(e => Fields.String(e, "text")));
    }

    // P5-37: two entries of one millisecond took random ids, so the second sorted first in about
    // one pair in three on a disk that commits in under a millisecond (the test above failed on
    // GitHub's runner). Fifty in a row are mostly of a shared millisecond there.
    [Fact]
    public void The_hubs_own_entry_ids_ascend_with_their_deviceSeq_within_one_millisecond()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var ids = Enumerable.Range(1, 50)
            .Select(i => Fields.String(temp.Store.AppendHubEntry(Fixtures.Tenant, Draft(EntryTypes.Note, e => e["text"] = $"note {i}")), "id")!)
            .ToList();
        for (var i = 1; i < ids.Count; i++)
        {
            Assert.True(string.CompareOrdinal(ids[i - 1], ids[i]) < 0, $"entry {i + 1}'s id {ids[i]} sorts before entry {i}'s {ids[i - 1]}");
        }
    }

    [Fact]
    public void An_invalid_hub_entry_is_refused_and_the_counter_does_not_move()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var error = Assert.Throws<ValidationError>(() => temp.Store.AppendHubEntry(Fixtures.Tenant, Draft(EntryTypes.Note)));
        Assert.Equal(SchemaShape.JournalEntry, error.Shape);
        Assert.Equal("/text", error.Pointer);
        Assert.Equal(0, temp.Store.HubDeviceSeq());
        Assert.Equal(13, temp.Store.AllEntries(Fixtures.Tenant).Count);

        // An unknown incident is refused too, not stored under a lie.
        Assert.Throws<InvalidOperationException>(() => temp.Store.AppendHubEntry(Fixtures.Tenant, Draft(EntryTypes.Note, e =>
        {
            e["text"] = "stray";
            e["incidentId"] = Fixtures.Id(999);
        })));
        Assert.Equal(0, temp.Store.HubDeviceSeq());
    }

    [Fact]
    public void A_hub_message_in_with_a_held_dedupeKey_returns_the_held_entry()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var incoming = Fixtures.WalkthroughEntry(Fixtures.W.FreeTextIn);
        var draft = Draft(EntryTypes.MessageIn, e =>
        {
            e["transport"] = Transports.Mesh;
            e["counterpartyId"] = Fixtures.Hans;
            e["text"] = Fields.String(incoming, "text");
            e["dedupeKey"] = Fields.String(incoming, "dedupeKey");
        });
        var stored = temp.Store.AppendHubEntry(Fixtures.Tenant, draft);
        Assert.Equal(Fixtures.W.FreeTextIn, Fields.String(stored, "id"));
        Assert.Equal(0, temp.Store.HubDeviceSeq());

        draft["dedupeKey"] = new string('1', 64);
        var fresh = temp.Store.AppendHubEntry(Fixtures.Tenant, draft);
        Assert.Equal(temp.Store.Identity.DeviceId, Fields.String(fresh, "deviceId"));
        Assert.Equal(1, temp.Store.HubDeviceSeq());
    }

    [Fact]
    public void Backup_writes_a_dated_copy_that_opens_with_the_same_rows()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var backups = Path.Combine(temp.Directory, "backups");
        var at = new DateTimeOffset(2026, 12, 5, 23, 15, 0, TimeSpan.Zero);
        var path = temp.Store.Backup(backups, at);
        Assert.Equal(Path.Combine(backups, "bcentral-20261205-231500.sqlite"), path);
        Assert.True(File.Exists(path));

        var copy = SqliteStore.Open(path, Fixtures.Validator);
        Assert.Equal(temp.Store.Identity.DeviceId, copy.Identity.DeviceId);
        Assert.Equal(13, copy.AllEntries(Fixtures.Tenant).Count);
        Assert.Equal(
            temp.Store.AllEntries(Fixtures.Tenant).Select(Jcs.Serialize),
            copy.AllEntries(Fixtures.Tenant).Select(Jcs.Serialize));

        // The same second again is not overwritten.
        Assert.Throws<IOException>(() => temp.Store.Backup(backups, at));
    }

    [Fact]
    public void A_validation_error_names_the_entry_and_the_pointer()
    {
        var entry = Fixtures.WalkthroughEntry(Fixtures.W.Order1);
        entry["timestamp"] = "yesterday";
        var failure = Fixtures.Validator.Check(SchemaShape.JournalEntry, entry);
        Assert.NotNull(failure);
        Assert.Equal(Fixtures.W.Order1, failure.Id);
        Assert.Equal("/timestamp", failure.Pointer);
        Assert.Equal(SchemaShape.JournalEntry, failure.Shape);
        Assert.Contains(Fixtures.W.Order1, failure.ToString(), StringComparison.Ordinal);

        var noStatus = Fixtures.WalkthroughEntry(Fixtures.W.Order1Sent);
        noStatus.Remove("newStatus");
        Assert.Equal("/newStatus", Fixtures.Validator.Check(SchemaShape.JournalEntry, noStatus)!.Pointer);

        var badEnum = Fixtures.WalkthroughEntry(Fixtures.W.Order1Sent);
        badEnum["newStatus"] = "roger";
        Assert.Equal("/newStatus", Fixtures.Validator.Check(SchemaShape.JournalEntry, badEnum)!.Pointer);

        var extra = Fixtures.WalkthroughEntry(Fixtures.W.Note);
        extra["seqNo"] = 1;
        Assert.NotNull(Fixtures.Validator.Check(SchemaShape.JournalEntry, extra));

        Assert.Null(Fixtures.Validator.Check(SchemaShape.JournalEntry, Fixtures.WalkthroughEntry(Fixtures.W.Note)));
        Assert.Null(Fixtures.Validator.Check(SchemaShape.Envelope, Fixtures.Walkthrough()));
    }

    [Fact]
    public void An_offset_timestamp_is_valid_and_sorts_as_its_instant()
    {
        Union.Import(temp.Store, Fixtures.Tenant, Fixtures.Walkthrough());
        var entry = Draft(EntryTypes.Note, e =>
        {
            e["text"] = "with offset";
            e["timestamp"] = "2026-10-28T21:00:00+02:00";
        });
        var stored = temp.Store.AppendHubEntry(Fixtures.Tenant, entry);
        Assert.Equal("2026-10-28T21:00:00+02:00", Fields.String(stored, "timestamp"));
        Assert.Equal("2026-10-28T19:00:00.0000000Z", Timestamps.Sortable("2026-10-28T21:00:00+02:00"));
    }

    // P5-17 (P5-09 saw `UNIQUE constraint failed: schema_migrations.version` once, from the
    // container's health check a second after the first start): eight openers of one brand-new
    // store leave a barrier together — half of them open the store as the hub does, half run
    // `bcentral identity`, the health check's command — fifty rounds, each on a new file. None
    // may fail, every one must read the same hub identity and the same association, and the
    // migrations are recorded once.
    public const int RaceRounds = 50;
    public const int RaceOpeners = 8;

    [Fact]
    public void Eight_openers_of_a_brand_new_store_at_the_same_instant_all_open_it_fifty_rounds()
    {
        for (var round = 0; round < RaceRounds; round++)
        {
            var directory = Path.Combine(temp.Directory, "race-" + round.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var barrier = new Barrier(RaceOpeners);
            var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
            var identities = new System.Collections.Concurrent.ConcurrentBag<string>();
            var associations = new System.Collections.Concurrent.ConcurrentBag<string>();
            var threads = new List<Thread>();
            for (var opener = 0; opener < RaceOpeners; opener++)
            {
                var healthCheck = opener % 2 == 1;
                var thread = new Thread(() =>
                {
                    try
                    {
                        if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
                        {
                            failures.Add("the openers never met at the barrier");
                            return;
                        }
                        if (healthCheck)
                        {
                            var stdout = new StringWriter();
                            var stderr = new StringWriter();
                            var code = Cli.Run(["identity", "--data", directory, "--contract", Fixtures.ContractDirectory], stdout, stderr, new StringReader(""));
                            if (code != 0)
                            {
                                failures.Add($"identity exited {code}: {stderr}");
                                return;
                            }
                            identities.Add(stdout.ToString().Trim());
                        }
                        else
                        {
                            var store = SqliteStore.OpenInDirectory(directory, Fixtures.Validator);
                            identities.Add(store.Identity.DeviceId);
                            associations.Add(store.HomeAssociationId(null));
                        }
                    }
                    catch (Exception error)
                    {
                        failures.Add(error.ToString());
                    }
                });
                threads.Add(thread);
                thread.Start();
            }
            foreach (var thread in threads)
            {
                thread.Join();
            }
            Assert.True(failures.IsEmpty, $"round {round + 1}: {string.Join(" | ", failures)}");
            Assert.Equal(RaceOpeners, identities.Count);
            Assert.True(Ulids.IsValid(Assert.Single(identities.Distinct(StringComparer.Ordinal))), $"round {round + 1}: one hub identity");
            Assert.Single(associations.Distinct(StringComparer.Ordinal));
            using var connection = new SqliteConnection($"Data Source={Path.Combine(directory, SqliteStore.FileName)}");
            connection.Open();
            Assert.Equal(Migrator.All().Select(migration => migration.Name), Migrator.Applied(connection));
        }
    }

    private static JsonObject Draft(string type, Action<JsonObject>? more = null)
    {
        var draft = new JsonObject
        {
            ["incidentId"] = Fixtures.Incident,
            ["timestamp"] = "2026-10-28T22:00:00.000Z",
            ["clockTrust"] = ClockTrusts.Ntp,
            ["operator"] = "hub",
            ["type"] = type,
        };
        more?.Invoke(draft);
        return draft;
    }
}
