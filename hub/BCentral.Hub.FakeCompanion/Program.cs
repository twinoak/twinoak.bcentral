using System.Globalization;
using System.Net;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.FakeCompanion;

// The fake companion as a console app: listens on a port, prints every frame, and takes
// commands on stdin (silent / resume / drop / down / up / msg / advert / gnss / quit) so a hub against it can be
// driven by hand — and, with --control-port, the same commands over TCP, one per connection,
// so a script (P4-07's e2e harness) can drive it as often as it likes.
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var port = 5000;
        var bind = IPAddress.Loopback;
        int? controlPort = null;
        var contacts = 3;
        var script = new CompanionScript { Name = "Fake", AckDelay = TimeSpan.FromMilliseconds(800), Time = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        var silent = false;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--port":
                        port = int.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                        break;
                    case "--bind":
                        bind = IPAddress.Parse(Next(args, ref i));
                        break;
                    case "--control-port":
                        controlPort = int.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                        break;
                    case "--name":
                        script.Name = Next(args, ref i);
                        break;
                    case "--contacts":
                        contacts = int.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                        break;
                    case "--ack-delay-ms":
                        script.AckDelay = TimeSpan.FromMilliseconds(int.Parse(Next(args, ref i), CultureInfo.InvariantCulture));
                        break;
                    case "--never-ack":
                        script.AckDelay = null;
                        break;
                    case "--time":
                        script.Time = uint.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                        break;
                    case "--max-contacts":
                        script.MaxContacts = int.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                        break;
                    case "--gnss":
                        {
                            var word = Next(args, ref i);
                            if (!script.SetGnss(word))
                            {
                                throw new ArgumentException($"--gnss must be {GnssWords}, not '{word}'");
                            }
                            break;
                        }
                    case "--silent":
                        silent = true;
                        break;
                    case "--help":
                    case "-h":
                        Console.Out.Write(Usage());
                        return 0;
                    default:
                        throw new ArgumentException($"unknown option '{args[i]}'");
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(error.Message);
            Console.Error.Write(Usage());
            return 2;
        }

        for (var i = 0; i < contacts; i++)
        {
            script.AddContact(ContactKey(i), ContactName(i));
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        var logger = new ConsoleLineLogger();
        await using var server = new FakeCompanionServer(script, logger) { Silent = silent };
        var fake = new Fake(server, script, port, bind);
        server.Start(port, bind);
        await using var control = new ControlPort(
            async (line, output) =>
            {
                // quit is stdin's: the stdin read does not wake on a token while the pipe is
                // open (a container's stdin is), so the process is stopped from outside.
                if (line is "quit" or "exit")
                {
                    output.WriteLine("quit is stdin's: stop the process instead");
                    return;
                }
                await CommandAsync(line, fake, output);
            },
            logger);
        if (controlPort is not null)
        {
            control.Start(controlPort.Value, bind);
        }
        Console.Out.WriteLine($"commands on stdin: silent | resume | drop | down | up | msg <text> | msg-from <n> <text> | advert <n> <name> | gnss <state> | contacts | sends | quit");

        for (; ; )
        {
            string? line;
            try
            {
                line = await Console.In.ReadLineAsync(cancel.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            if (line is null)
            {
                // No terminal: run until Ctrl+C or the process is killed.
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancel.Token);
                }
                catch (OperationCanceledException)
                {
                }
                break;
            }
            if (!await CommandAsync(line.Trim(), fake, Console.Out))
            {
                break;
            }
        }
        await control.StopAsync();
        await server.StopAsync();
        return 0;
    }

    // What a command acts on: the server, its script, and the port and address to listen on
    // again after `down`.
    private sealed record Fake(FakeCompanionServer Server, CompanionScript Script, int Port, IPAddress Bind);

    // One command, its output on `output`. False on quit.
    private static async Task<bool> CommandAsync(string line, Fake fake, TextWriter output)
    {
        var (server, script) = (fake.Server, fake.Script);
        var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return true;
        }
        switch (parts[0])
        {
            case "silent":
                server.Silent = true;
                output.WriteLine("silent: frames are read and not answered");
                return true;
            case "resume":
                server.Silent = false;
                output.WriteLine("answering again");
                return true;
            case "drop":
                server.DropConnections();
                output.WriteLine("connections dropped");
                return true;
            case "down":
                // The companion goes away: the port closes and every connection with it, so the
                // hub's reconnects are refused until `up`.
                await server.StopAsync();
                output.WriteLine($"down: port {fake.Port} closed, connections dropped");
                return true;
            case "up":
                if (server.Listening)
                {
                    output.WriteLine("already up");
                    return true;
                }
                server.Start(fake.Port, fake.Bind);
                output.WriteLine($"up: listening on {fake.Bind}:{fake.Port} again");
                return true;
            case "msg":
                {
                    var first = script.Contacts.FirstOrDefault();
                    if (first is null || parts.Length < 2)
                    {
                        output.WriteLine("msg needs a text and at least one contact");
                        return true;
                    }
                    server.Receive(first.PublicKey, parts[1], null, 0);
                    output.WriteLine($"queued from {first.Name}: {parts[1]}");
                    return true;
                }
            case "msg-from":
                {
                    var rest = parts.Length > 1 ? parts[1].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
                    var list = script.Contacts;
                    if (rest.Length < 2 || !int.TryParse(rest[0], CultureInfo.InvariantCulture, out var index) || index < 1 || index > list.Count)
                    {
                        output.WriteLine($"msg-from <n> <text>, n from 1 to {list.Count}");
                        return true;
                    }
                    server.Receive(list[index - 1].PublicKey, rest[1], null, 0);
                    output.WriteLine($"queued from {list[index - 1].Name}: {rest[1]}");
                    return true;
                }
            case "advert":
                {
                    var rest = parts.Length > 1 ? parts[1].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
                    if (rest.Length < 2 || !int.TryParse(rest[0], CultureInfo.InvariantCulture, out var index) || index < 1 || index > 0xef)
                    {
                        output.WriteLine("advert <n> <name>, n from 1 to 239 (the key is the fixed key of contact n)");
                        return true;
                    }
                    var key = ContactKey(index - 1);
                    output.WriteLine(server.Advert(key, rest[1])
                        ? $"advert heard from {rest[1]}  {key}"
                        : $"advert from {rest[1]} not taken: the contact table is full");
                    return true;
                }
            case "gnss":
                if (parts.Length < 2 || !script.SetGnss(parts[1]))
                {
                    output.WriteLine($"gnss <state>, one of {GnssWords}");
                    return true;
                }
                output.WriteLine(script.GnssFixLine is null
                    ? "gnss: the firmware reports nothing (protocol 7); the hub reads the protocol on its next connect"
                    : $"gnss: `gps fix` answers \"{script.GnssFixLine}\" (protocol {script.ProtocolVersion}; the hub reads the protocol on its next connect)");
                return true;
            case "contacts":
                foreach (var contact in script.Contacts)
                {
                    output.WriteLine($"{contact.Name}  {contact.PublicKey}");
                }
                return true;
            case "sends":
                foreach (var sent in script.Sends)
                {
                    output.WriteLine($"to {sent.KeyPrefix}… attempt {sent.Attempt} at {sent.Timestamp}: {sent.Text}");
                }
                return true;
            case "quit":
            case "exit":
                return false;
            default:
                output.WriteLine("commands: silent | resume | drop | down | up | msg <text> | msg-from <n> <text> | advert <n> <name> | gnss <state> | contacts | sends | quit");
                return true;
        }
    }

    private const string GnssWords = "fix | earlier | last | searching | off | absent | unknown";

    // Fixed keys so a register can be bound to them in advance: 0x10 + n repeated 32 times.
    public static string ContactKey(int index)
    {
        return string.Concat(Enumerable.Repeat(((byte)(0x10 + index)).ToString("x2", CultureInfo.InvariantCulture), Wire.PubKeySize));
    }

    public static string ContactName(int index)
    {
        string[] names = ["Hans", "Peter", "Anne", "Mette", "Lars", "Sofie"];
        return index < names.Length ? names[index] : $"Radio {index + 1}";
    }

    private static string Next(string[] args, ref int i)
    {
        if (i + 1 >= args.Length)
        {
            throw new ArgumentException($"{args[i]} needs a value");
        }
        i++;
        return args[i];
    }

    private static string Usage()
    {
        return """
            BCentral.Hub.FakeCompanion [options]

            options
              --port <n>           the TCP port (default 5000)
              --bind <address>     the address to listen on (default 127.0.0.1)
              --control-port <n>   also take the stdin commands (quit excepted) over TCP on this
                                   port, one per connection, answered with the output and "ok"
              --name <name>        the companion's node name (default Fake)
              --contacts <n>       how many contacts the companion knows (default 3: Hans, Peter, Anne)
              --ack-delay-ms <ms>  how long after SENT the delivery receipt follows (default 800)
              --never-ack          no delivery receipts: every message is given up
              --time <epoch>       the companion's clock in epoch seconds (default: now)
              --max-contacts <n>   the contact table's capacity (default 200)
              --gnss <state>       what the firmware says about its GNSS fix (default unknown; the
                                   states are under gnss below)
              --silent             start silent (frames read, nothing answered)

            stdin (and the control port)
              silent | resume      stop / start answering (the hub goes blind, then recovers)
              drop                 close every connection (the hub reconnects at once)
              down | up            close the port and every connection / listen again (the hub's
                                   reconnects are refused in between)
              msg <text>           a message from the first contact
              msg-from <n> <text>  a message from contact n
              advert <n> <name>    the companion hears an advert from the node with contact n's fixed
                                   key: it learns the node by itself (while its table has room)
                                   and pushes NEW_ADVERT; the hub reads the contact list again
              gnss <state>         the answer to the hub's `gps fix`: fix (a fix now) | earlier (one
                                   before, none now, the receiver not running) | last (the same
                                   in the documentation's spelling, "> Last fix", searching) |
                                   searching (none since start, the receiver running) | off (none
                                   since start, the receiver not running) | absent (no receiver)
                                   | unknown (a firmware that reports nothing)
              contacts | sends     what the companion holds / what it was asked to send
              quit

            """;
    }

    // One line per event on stdout; the console app has no logging provider package.
    private sealed class ConsoleLineLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= LogLevel.Information;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Console.Out.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {formatter(state, exception)}");
        }
    }
}
