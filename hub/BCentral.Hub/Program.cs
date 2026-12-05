// The hub executable: with no command it serves (the container's entry point); the commands work
// on the store directly — `backup` (a dated copy under the data directory's backups/), `identity`
// (the hub's own deviceId), `hash-password` (a PBKDF2 hash for the environment), `box add <short>`
// (a hub pairing code for the box of that name).

using BCentral.Hub.Auth;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;
using BCentral.Hub.Http;

return Cli.Run(args, Console.Out, Console.Error, Console.In);

internal static class Cli
{
    private const string DataVariable = "BCENTRAL_DATA";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        if (args.Length == 0 || args[0] == "serve")
        {
            var app = HubHost.Build(args.Length == 0 ? args : args[1..]);
            app.Run();
            return 0;
        }
        if (args[0] is "--help" or "-h" or "help")
        {
            stdout.Write(Usage());
            return 0;
        }
        try
        {
            switch (args[0])
            {
                case "backup":
                    {
                        var options = Options.Parse(args.Skip(1));
                        var store = OpenStore(options);
                        var directory = options.Backups ?? Path.Combine(options.Data, "backups");
                        var path = store.Backup(directory, DateTimeOffset.UtcNow);
                        stdout.WriteLine(path);
                        return 0;
                    }
                case "identity":
                    {
                        var store = OpenStore(Options.Parse(args.Skip(1)));
                        stdout.WriteLine(store.Identity.DeviceId);
                        return 0;
                    }
                case "hash-password":
                case "--hash-password":
                    {
                        // The password comes on stdin (one line) so it is in no shell history or
                        // process list; an argument is accepted for scripts that know the cost.
                        var password = args.Length > 1 ? args[1] : stdin.ReadLine();
                        if (string.IsNullOrEmpty(password) || password.Length < 8)
                        {
                            stderr.WriteLine("a password of at least 8 characters is required (on stdin, or as the argument)");
                            return 1;
                        }
                        stdout.WriteLine(Passwords.Hash(password));
                        return 0;
                    }
                case "box":
                    {
                        if (args.Length < 3 || args[1] != "add")
                        {
                            stderr.WriteLine("usage: bcentral box add <short> [--data <dir>] [--contract <dir>]");
                            return 2;
                        }
                        var name = args[2];
                        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$"))
                        {
                            stderr.WriteLine("the box name must match ^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$ (BoxName in the contract)");
                            return 1;
                        }
                        var options = Options.Parse(args.Skip(3));
                        var store = OpenStore(options);
                        var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
                        var invitations = new Invitations(store, new SystemClock(), new RateLimits());
                        var (code, expiresAt) = invitations.MintPairing(home, name);
                        stdout.WriteLine(code);
                        stderr.WriteLine($"pairing code for box '{name}' in association {home}, valid until {BCentral.Hub.Core.Journal.Timestamps.Wire(expiresAt)}, single use");
                        return 0;
                    }
                default:
                    stderr.WriteLine($"unknown command '{args[0]}'");
                    stderr.Write(Usage());
                    return 2;
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or FileNotFoundException or InvalidOperationException)
        {
            stderr.WriteLine(error.Message);
            return 1;
        }
    }

    private static SqliteStore OpenStore(Options options)
    {
        var validator = SchemaValidator.Load(options.Contract);
        return SqliteStore.OpenInDirectory(options.Data, validator);
    }

    private static string Usage()
    {
        return """
            bcentral [serve]                 run the hub (the container's default)
            bcentral <command> [options]

            commands
              backup                 copy the store to <backups>/bcentral-<yyyyMMdd-HHmmss>.sqlite and print the path
              identity               print this hub's deviceId (minted on first start)
              hash-password          read a password from stdin and print its PBKDF2 hash for BCENTRAL_*_PASSWORD_HASH
              box add <short>        print a one-time pairing code (24 h) for the box named <short>

            options
              --data <dir>       the data directory (default: $BCENTRAL_DATA, else ./data); holds bcentral.sqlite
              --backups <dir>    where backups go (default: <data>/backups)
              --contract <dir>   where the contract files are (default: $BCENTRAL_CONTRACT, /contract, or the repository's contract/)

            The server is configured by environment variables (deploy/README.md).

            """;
    }

    private sealed class Options
    {
        public string Data { get; private set; } = Environment.GetEnvironmentVariable(DataVariable) ?? "data";
        public string? Backups { get; private set; }
        public string? Contract { get; private set; } = Environment.GetEnvironmentVariable(BCentral.Hub.Core.Config.ContractLocator.EnvironmentVariable);

        public static Options Parse(IEnumerable<string> args)
        {
            var options = new Options();
            var list = args.ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var value = i + 1 < list.Count ? list[i + 1] : throw new ArgumentException($"{list[i]} needs a value");
                switch (list[i])
                {
                    case "--data":
                        options.Data = value;
                        break;
                    case "--backups":
                        options.Backups = value;
                        break;
                    case "--contract":
                        options.Contract = value;
                        break;
                    default:
                        throw new ArgumentException($"unknown option '{list[i]}'");
                }
                i++;
            }
            return options;
        }
    }
}

// WebApplicationFactory<Program> in the tests finds the entry point through this type.
public partial class Program
{
}
