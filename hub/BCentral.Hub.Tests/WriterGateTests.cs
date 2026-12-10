using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using Microsoft.Data.Sqlite;
using Xunit;
using Wait = BCentral.Hub.Tests.Radio.Wait;

namespace BCentral.Hub.Tests;

// P5-26: the writers of a store take turns in the order they asked. No test here lets a sleep
// stand in for an order: a writer is held inside its transaction by the work it was given, and
// the test waits until the gate itself counts the others as waiting.
public sealed class WriterGateTests : IDisposable
{
    private readonly TempStore temp = new();
    private readonly string association = Ulids.New();
    private readonly ConcurrentQueue<Exception> failures = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    private Thread Start(Action work)
    {
        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception error)
            {
                failures.Enqueue(error);
            }
        });
        thread.Start();
        return thread;
    }

    private static void Hold(ManualResetEventSlim until)
    {
        Assert.True(until.Wait(Wait.Limit), "the test never released the writer it held");
    }

    [Fact]
    public async Task The_turn_goes_to_the_writer_that_has_waited_longest_and_one_that_comes_straight_back_stands_last()
    {
        var store = temp.Store;
        var gate = store.Writers;
        var order = new ConcurrentQueue<string>();
        var turns = new ConcurrentQueue<WriterTurn>();
        gate.Watch = turns.Enqueue;
        using var aInside = new ManualResetEventSlim();
        using var aMayGo = new ManualResetEventSlim();
        using var bInside = new ManualResetEventSlim();
        using var bMayGo = new ManualResetEventSlim();

        // A is held inside its transaction, and comes straight back for a second one.
        var a = Start(() =>
        {
            store.Transact(_ =>
            {
                aInside.Set();
                Hold(aMayGo);
                order.Enqueue("A");
            });
            store.Transact(_ => order.Enqueue("A again"));
        });
        Assert.True(aInside.Wait(Wait.Limit));

        // B asks, then C: each is waited for until the gate counts it.
        var b = Start(() => store.Transact(_ =>
        {
            order.Enqueue("B");
            bInside.Set();
            Hold(bMayGo);
        }));
        await Wait.Until(() => gate.Waiting == 1, "B to stand at the gate");
        var c = Start(() => store.Transact(_ => order.Enqueue("C")));
        await Wait.Until(() => gate.Waiting == 2, "C to stand behind B");

        // A is released: B runs — not C, and not A, whose thread asks again at once.
        aMayGo.Set();
        Assert.True(bInside.Wait(Wait.Limit));
        await Wait.Until(() => gate.Waiting == 2, "A to stand behind C");
        // D asks while B runs, and comes after C and after the A that came back.
        var d = Start(() => store.Transact(_ => order.Enqueue("D")));
        await Wait.Until(() => gate.Waiting == 3, "D to stand behind A");
        Assert.Equal(new[] { "A", "B" }, order.ToArray());

        bMayGo.Set();
        foreach (var thread in new[] { a, b, c, d })
        {
            Assert.True(thread.Join(Wait.Limit));
        }
        Assert.Empty(failures);
        Assert.Equal(new[] { "A", "B", "C", "A again", "D" }, order.ToArray());
        Assert.Equal(0, gate.Waiting);
        // The gate's own count says the same: five turns, in the order they were given, and
        // everyone but the first A stood in the queue for theirs.
        var seen = turns.ToList();
        Assert.Equal(5, seen.Count);
        Assert.Equal(seen.Select(turn => turn.Number).OrderBy(number => number).ToArray(), seen.Select(turn => turn.Number).ToArray());
        Assert.Equal(new[] { false, true, true, true, true }, seen.Select(turn => turn.Waited).ToArray());
        Assert.Equal(a.ManagedThreadId, seen[3].Thread);
    }

    [Fact]
    public void A_reader_does_not_wait_at_the_gate_and_reads_the_journal_while_a_writer_is_inside()
    {
        var store = temp.Store;
        var incident = Ulids.New();
        store.Transact(writer => writer.UpsertIncident(association, Incident(incident)));
        store.AppendHubEntry(association, HubNote(incident, "før"));
        using var inside = new ManualResetEventSlim();
        using var mayGo = new ManualResetEventSlim();
        var writing = Start(() => store.Transact(writer =>
        {
            writer.AppendHubEntry(association, HubNote(incident, "ikke gemt endnu"));
            inside.Set();
            Hold(mayGo);
        }));
        Assert.True(inside.Wait(Wait.Limit));

        // The writer is inside and has written; the journal answers, with what is committed.
        var entries = store.AllEntries(association);
        Assert.Equal(new[] { "før" }, entries.Select(entry => Fields.RequireString(entry, "text")).ToArray());
        Assert.Single(store.EntriesForIncident(association, incident));
        Assert.NotNull(store.Incident(association, incident));
        Assert.Equal(1, store.HubDeviceSeq());
        Assert.Equal(0, store.Writers.Waiting);
        Assert.False(mayGo.IsSet);

        mayGo.Set();
        Assert.True(writing.Join(Wait.Limit));
        Assert.Empty(failures);
        Assert.Equal(2, store.AllEntries(association).Count);
    }

    [Fact]
    public void A_writer_that_waits_past_the_limit_gets_StoreBusyException_and_has_written_nothing()
    {
        var store = temp.Store;
        var incident = Ulids.New();
        store.Transact(writer => writer.UpsertIncident(association, Incident(incident)));
        // A second store on the same file, opened while the gate is free (an opener takes a turn).
        var second = temp.Reopen();
        store.Writers.Wait = TimeSpan.FromMilliseconds(200);
        using var inside = new ManualResetEventSlim();
        using var mayGo = new ManualResetEventSlim();
        var holder = Start(() => store.Transact(_ =>
        {
            inside.Set();
            Hold(mayGo);
        }));
        Assert.True(inside.Wait(Wait.Limit));

        var busy = Assert.Throws<StoreBusyException>(() => store.AppendHubEntry(association, HubNote(incident, "for sent")));
        Assert.Contains("0.2 s", busy.Message, StringComparison.Ordinal);
        // It left the queue, and the second store on the same file stands at the same gate.
        Assert.Equal(0, store.Writers.Waiting);
        Assert.Same(store.Writers, second.Writers);
        Assert.Throws<StoreBusyException>(() => second.PutMeta("test.key", "x"));

        mayGo.Set();
        Assert.True(holder.Join(Wait.Limit));
        Assert.Empty(failures);
        Assert.Empty(store.AllEntries(association));
        Assert.Null(store.GetMeta("test.key"));
        // The gate is free again: the same write goes through.
        store.AppendHubEntry(association, HubNote(incident, "nu"));
        Assert.Single(store.AllEntries(association));
    }

    // Another process holds the file (here: a connection of its own, as `bcentral backup-set` or a
    // second hub would be). The writer has its turn at the gate and SQLite refuses it as busy
    // after its own timeout: the same named exception, and nothing written. Ten seconds long,
    // because SQLite's busy timeout is the thing under test and stays as it is.
    [Fact]
    public void A_store_another_process_holds_past_SQLites_busy_timeout_is_the_same_exception()
    {
        var store = temp.Store;
        using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.Path, Pooling = false }.ToString());
        other.Open();
        using (var begin = other.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE";
            begin.ExecuteNonQuery();
        }
        var started = System.Diagnostics.Stopwatch.StartNew();
        var busy = Assert.Throws<StoreBusyException>(() => store.PutMeta("test.key", "x"));
        Assert.IsType<SqliteException>(busy.InnerException);
        Assert.InRange(started.Elapsed, TimeSpan.FromSeconds(SqliteStore.BusyTimeoutSeconds - 1), TimeSpan.FromSeconds(SqliteStore.BusyTimeoutSeconds + 20));
        using (var rollback = other.CreateCommand())
        {
            rollback.CommandText = "ROLLBACK";
            rollback.ExecuteNonQuery();
        }
        Assert.Null(store.GetMeta("test.key"));
        store.PutMeta("test.key", "x");
        Assert.Equal("x", store.GetMeta("test.key"));
    }

    [Fact]
    public void A_write_begun_inside_a_write_of_the_same_thread_is_refused_at_once()
    {
        var store = temp.Store;
        var error = Assert.Throws<InvalidOperationException>(() => store.Transact(_ => store.PutMeta("test.key", "x")));
        Assert.Contains("inside another write", error.Message, StringComparison.Ordinal);
        Assert.Null(store.GetMeta("test.key"));
        // The outer turn was given back.
        store.PutMeta("test.key", "y");
        Assert.Equal("y", store.GetMeta("test.key"));
    }

    // Nothing writes round the gate. The sources say so: a write transaction begins in two
    // places of the store — Transact, behind the gate, and the opener (Open and the migrator it
    // calls, which Open runs behind the gate as well) — and nowhere else in the hub; no SQL
    // spells BEGIN; and a statement that writes cannot be run without a transaction, because
    // Execute and MetaPut take one that is not optional.
    [Fact]
    public void Every_write_transaction_begins_behind_the_gate_or_in_the_opener()
    {
        var hub = Path.Combine(Path.GetDirectoryName(Fixtures.ContractDirectory)!, "hub");
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var project in new[] { "BCentral.Hub.Core", "BCentral.Hub" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(hub, project), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(hub, file).Replace('\\', '/');
                if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
                {
                    continue;
                }
                sources[relative] = WithoutComments(File.ReadAllText(file));
            }
        }
        const string Store = "BCentral.Hub.Core/Store/SqliteStore.cs";
        const string Auth = "BCentral.Hub.Core/Store/SqliteStore.Auth.cs";
        const string Migrations = "BCentral.Hub.Core/Store/Migrator.cs";
        Assert.Contains(Store, sources.Keys);
        Assert.Contains(Auth, sources.Keys);
        Assert.Contains(Migrations, sources.Keys);

        // Where a transaction begins.
        var begins = sources.ToDictionary(pair => pair.Key, pair => Count(pair.Value, "BeginTransaction("), StringComparer.Ordinal);
        Assert.Equal(
            new[] { $"{Migrations}: 1", $"{Store}: 2" },
            begins.Where(pair => pair.Value > 0).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}: {pair.Value}"));
        foreach (var pair in sources)
        {
            Assert.False(Regex.IsMatch(pair.Value, @"\bBEGIN\b"), $"{pair.Key} spells BEGIN in SQL");
            Assert.False(Regex.IsMatch(pair.Value, @"\bSAVEPOINT\b"), $"{pair.Key} spells SAVEPOINT in SQL");
        }

        // Transact: the gate, then the transaction, then the gate given back.
        var transact = Method(sources[Store], "public T Transact<T>(Func<Writer, T> work)");
        InOrder(transact, "writers.Enter();", "BeginTransaction(", "transaction.Commit();", "writers.Leave();");
        // Open: the gate, the migrator, the identity's transaction, the gate given back.
        var open = Method(sources[Store], "public static SqliteStore Open(string path, SchemaValidator validator)");
        InOrder(open, "gate.Enter(", "Migrator.Apply(connection);", "BeginTransaction(", "gate.Leave();");
        // The migrator's one transaction is in Apply, which only Open calls outside the tests.
        Assert.Contains("BeginTransaction(", Method(sources[Migrations], "public static IReadOnlyList<string> Apply(SqliteConnection connection)"), StringComparison.Ordinal);
        Assert.Equal(
            new[] { Store },
            sources.Where(pair => pair.Value.Contains("Migrator.Apply(", StringComparison.Ordinal)).Select(pair => pair.Key));

        // A statement that writes is run by Execute alone, and Execute asks for a transaction.
        var statements = sources.ToDictionary(pair => pair.Key, pair => Count(pair.Value, "ExecuteNonQuery("), StringComparer.Ordinal);
        Assert.Equal(
            new[] { $"{Migrations}: 2", $"{Store}: 1" },
            statements.Where(pair => pair.Value > 0).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}: {pair.Value}"));
        Assert.Contains("private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,", sources[Store], StringComparison.Ordinal);
        Assert.Contains("private static void MetaPut(SqliteConnection connection, SqliteTransaction transaction, string key, string value)", sources[Store], StringComparison.Ordinal);
        Assert.Contains("ExecuteNonQuery(", Method(sources[Store], "private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, Action<SqliteParameterCollection> bind)"), StringComparison.Ordinal);
        foreach (var file in new[] { Store, Auth })
        {
            Assert.DoesNotContain("Execute(connection, null", sources[file], StringComparison.Ordinal);
            Assert.DoesNotContain("MetaPut(connection, null", sources[file], StringComparison.Ordinal);
        }
        // And nobody but the store opens a connection to write through: the hub's other
        // connections are the backup's destination and read-only checks, all in the store.
        Assert.Equal(
            new[] { Store },
            sources.Where(pair => pair.Value.Contains("new SqliteConnection(", StringComparison.Ordinal)).Select(pair => pair.Key));
    }

    private static string WithoutComments(string source)
    {
        return string.Join('\n', source.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
    }

    private static int Count(string text, string what)
    {
        return Regex.Matches(text, Regex.Escape(what)).Count;
    }

    // The body of a method of a class at the first nesting level: from its signature to the
    // closing brace at the method's own indentation.
    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no method {signature}");
        var lineStart = source.LastIndexOf('\n', start) + 1;
        var indent = source[lineStart..start];
        var end = source.IndexOf("\n" + indent + "}", start, StringComparison.Ordinal);
        Assert.True(end > start, $"no end of {signature}");
        return source[start..end];
    }

    private static void InOrder(string text, params string[] parts)
    {
        var at = 0;
        foreach (var part in parts)
        {
            var found = text.IndexOf(part, at, StringComparison.Ordinal);
            Assert.True(found >= 0, $"'{part}' is missing, or not after what must come before it, in:\n{text}");
            at = found + part.Length;
        }
    }

    private static JsonObject Incident(string id)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = "Strømafbrydelse",
            ["createdAt"] = "2026-12-06T10:00:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = Ulids.New(),
            ["updatedAt"] = "2026-12-06T10:00:00Z",
            ["createdBy"] = "Thomas",
        };
    }

    private static JsonObject HubNote(string incidentId, string text)
    {
        return new JsonObject
        {
            ["incidentId"] = incidentId,
            ["timestamp"] = "2026-12-06T11:00:00Z",
            ["clockTrust"] = ClockTrusts.Ntp,
            ["operator"] = "hub",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }
}
