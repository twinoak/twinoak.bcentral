using System.Globalization;
using System.Net;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.FakeCompanion;

// The fake companion as a console app: listens on a port, prints every frame, and takes
// commands on stdin (silent / resume / drop / msg / quit) so a hub against it can be driven by
// hand or by a script (P4-07's e2e harness).
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var port = 5000;
        var bind = IPAddress.Loopback;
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
        server.Start(port, bind);
        Console.Out.WriteLine($"commands on stdin: silent | resume | drop | msg <text> | msg-from <n> <text> | contacts | sends | quit");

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
            if (!Command(line.Trim(), server, script))
            {
                break;
            }
        }
        await server.StopAsync();
        return 0;
    }

    // False on quit.
    private static bool Command(string line, FakeCompanionServer server, CompanionScript script)
    {
        var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return true;
        }
        switch (parts[0])
        {
            case "silent":
                server.Silent = true;
                Console.Out.WriteLine("silent: frames are read and not answered");
                return true;
            case "resume":
                server.Silent = false;
                Console.Out.WriteLine("answering again");
                return true;
            case "drop":
                server.DropConnections();
                Console.Out.WriteLine("connections dropped");
                return true;
            case "msg":
                {
                    var first = script.Contacts.FirstOrDefault();
                    if (first is null || parts.Length < 2)
                    {
                        Console.Out.WriteLine("msg needs a text and at least one contact");
                        return true;
                    }
                    server.Receive(first.PublicKey, parts[1], null, 0);
                    Console.Out.WriteLine($"queued from {first.Name}: {parts[1]}");
                    return true;
                }
            case "msg-from":
                {
                    var rest = parts.Length > 1 ? parts[1].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
                    var list = script.Contacts;
                    if (rest.Length < 2 || !int.TryParse(rest[0], CultureInfo.InvariantCulture, out var index) || index < 1 || index > list.Count)
                    {
                        Console.Out.WriteLine($"msg-from <n> <text>, n from 1 to {list.Count}");
                        return true;
                    }
                    server.Receive(list[index - 1].PublicKey, rest[1], null, 0);
                    Console.Out.WriteLine($"queued from {list[index - 1].Name}: {rest[1]}");
                    return true;
                }
            case "contacts":
                foreach (var contact in script.Contacts)
                {
                    Console.Out.WriteLine($"{contact.Name}  {contact.PublicKey}");
                }
                return true;
            case "sends":
                foreach (var sent in script.Sends)
                {
                    Console.Out.WriteLine($"to {sent.KeyPrefix}… attempt {sent.Attempt} at {sent.Timestamp}: {sent.Text}");
                }
                return true;
            case "quit":
            case "exit":
                return false;
            default:
                Console.Out.WriteLine("commands: silent | resume | drop | msg <text> | msg-from <n> <text> | contacts | sends | quit");
                return true;
        }
    }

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
              --name <name>        the companion's node name (default Fake)
              --contacts <n>       how many contacts the companion knows (default 3: Hans, Peter, Anne)
              --ack-delay-ms <ms>  how long after SENT the delivery receipt follows (default 800)
              --never-ack          no delivery receipts: every message is given up
              --time <epoch>       the companion's clock in epoch seconds (default: now)
              --max-contacts <n>   the contact table's capacity (default 200)
              --silent             start silent (frames read, nothing answered)

            stdin
              silent | resume      stop / start answering (the hub goes blind, then recovers)
              drop                 close every connection (the hub reconnects)
              msg <text>           a message from the first contact
              msg-from <n> <text>  a message from contact n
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
