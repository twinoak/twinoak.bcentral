using System.Collections.Concurrent;
using System.Diagnostics;

namespace BCentral.Hub.Core.Store;

// The store could not be written to within its wait (P5-26): the writers ahead in this process
// did not finish in time, or another process held the file past SQLite's busy timeout. Nothing
// of the refused write was stored. A route answers 503 store_unavailable with Retry-After; who
// else writes, and what each does with this, is listed in tasks/phase-5/reports/P5-26.md.
public sealed class StoreBusyException : Exception
{
    public StoreBusyException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

// One turn at the gate as a test sees it: how many turns had been given when the writer asked,
// which turn it got, on which thread, and whether it stood in the queue for it. `Number - Asked - 1`
// turns were given to others between the asking and the turn.
public sealed record WriterTurn(long Asked, long Number, int Thread, bool Waited);

// The queue of a store file's writers in this process (P5-26). SQLite's wait for the write lock
// is not a queue: a connection that finds the store busy sleeps and asks again, and a writer that
// commits and begins again at once has the lock back before the sleeper looks — a push stood ten
// seconds behind a loop that never paused and got "database is locked". So every write
// transaction begins behind this gate, one per store file, shared by every SqliteStore on that
// path.
//
// What it is made of: one monitor (`sync`), a flag (`taken`) and a linked list of the waiters in
// the order they asked. The order holds because the turn is never put back on the table while
// someone waits: Leave, under the monitor, takes the first waiter off the list and writes the
// turn's number on it — `taken` stays true throughout — and only then wakes the waiters, each of
// which looks at its own number and at nothing else. A writer that comes straight back finds
// `taken` set and goes to the end of the list, however fast it is and however slowly the woken
// thread gets going. (A `lock` or a SemaphoreSlim alone is released and then won by whoever asks
// first afterwards, which is the fault this replaces.)
//
// The wait has one limit, counted from when the writer asked; past it the writer leaves the list
// and gets StoreBusyException. The work behind the gate is synchronous, so the turn belongs to
// one thread from Enter to Leave; a write begun inside a write of the same thread could only wait
// for itself and is refused at once as the programming error it is.
public sealed class WriterGate
{
    private static readonly ConcurrentDictionary<string, WriterGate> Gates = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly object sync = new();
    private readonly LinkedList<Waiter> waiters = new();
    private bool taken;
    private int holder;
    private long turns;
    private TimeSpan wait;

    private WriterGate(TimeSpan wait)
    {
        this.wait = wait;
    }

    // The gate of a store file: the same one for every caller in the process that names the path.
    public static WriterGate For(string path, TimeSpan wait)
    {
        return Gates.GetOrAdd(System.IO.Path.GetFullPath(path), _ => new WriterGate(wait));
    }

    // How long a writer waits for its turn. The store's busy timeout; a test sets it short.
    public TimeSpan Wait
    {
        get
        {
            lock (sync)
            {
                return wait;
            }
        }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            lock (sync)
            {
                wait = value;
            }
        }
    }

    // The writers standing in the queue at this moment (the one that has the turn is not one).
    public int Waiting
    {
        get
        {
            lock (sync)
            {
                return waiters.Count;
            }
        }
    }

    // The turns given since the process started.
    public long Turns
    {
        get
        {
            lock (sync)
            {
                return turns;
            }
        }
    }

    // Told of every turn as it is given, on the thread that got it (the tests count with it).
    public Action<WriterTurn>? Watch { get; set; }

    // Takes the turn, waiting behind everyone who asked earlier, at most `limit` (the gate's own
    // wait when null). Every Enter that returns is followed by one Leave.
    public void Enter(TimeSpan? limit = null)
    {
        var me = Environment.CurrentManagedThreadId;
        long asked;
        long number;
        var waited = false;
        lock (sync)
        {
            if (taken && holder == me)
            {
                throw new InvalidOperationException("a write to the store was begun inside another write on the same thread; it could only wait for itself");
            }
            asked = turns;
            if (!taken)
            {
                // Nobody waits either: a waiter only ever stands behind a turn that is taken.
                taken = true;
                holder = me;
                number = ++turns;
            }
            else
            {
                waited = true;
                var patience = limit ?? wait;
                var since = Stopwatch.StartNew();
                var node = waiters.AddLast(new Waiter(me));
                while (node.Value.Number == 0)
                {
                    var left = patience - since.Elapsed;
                    if (left > TimeSpan.Zero)
                    {
                        Monitor.Wait(sync, left);
                        continue;
                    }
                    // Past the limit, and the turn has not been handed to this writer.
                    waiters.Remove(node);
                    throw new StoreBusyException($"the store's writers did not make room within {patience.TotalSeconds:0.###} s");
                }
                number = node.Value.Number;
            }
        }
        try
        {
            Watch?.Invoke(new WriterTurn(asked, number, me, waited));
        }
        catch
        {
            // The caller never learns it had the turn, so nobody would give it back.
            Leave();
            throw;
        }
    }

    // Gives the turn to the writer that has waited longest; with nobody waiting it is free.
    public void Leave()
    {
        lock (sync)
        {
            var next = waiters.First;
            if (next is null)
            {
                taken = false;
                holder = 0;
                return;
            }
            waiters.RemoveFirst();
            holder = next.Value.Thread;
            next.Value.Number = ++turns;
            Monitor.PulseAll(sync);
        }
    }

    private sealed class Waiter
    {
        public Waiter(int thread)
        {
            Thread = thread;
        }

        public int Thread { get; }
        // The turn it was given; 0 while it waits. Read and written under the gate's monitor.
        public long Number { get; set; }
    }
}
