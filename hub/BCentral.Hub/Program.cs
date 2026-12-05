// The hub executable. P4-02 gives it the CLI that works on the store directly: `backup` (a
// dated copy under the data directory's backups/, hub/README.md says how to restore) and
// `identity` (the hub's own deviceId, minted on first start). The HTTP server comes with P4-03.

using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;

return Cli.Run(args, Console.Out, Console.Error);

internal static class Cli
{
    private const string DataVariable = "BCENTRAL_DATA";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            stdout.Write(Usage());
            return args.Length == 0 ? 2 : 0;
        }
        try
        {
            var options = Options.Parse(args.Skip(1));
            switch (args[0])
            {
                case "backup":
                    {
                        var store = OpenStore(options);
                        var directory = options.Backups ?? Path.Combine(options.Data, "backups");
                        var path = store.Backup(directory, DateTimeOffset.UtcNow);
                        stdout.WriteLine(path);
                        return 0;
                    }
                case "identity":
                    {
                        var store = OpenStore(options);
                        stdout.WriteLine(store.Identity.DeviceId);
                        return 0;
                    }
                default:
                    stderr.WriteLine($"unknown command '{args[0]}'");
                    stderr.Write(Usage());
                    return 2;
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or FileNotFoundException)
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
            bcentral <command> [options]

            commands
              backup      copy the store to <backups>/bcentral-<yyyyMMdd-HHmmss>.sqlite and print the path
              identity    print this hub's deviceId (minted on first start)

            options
              --data <dir>       the data directory (default: $BCENTRAL_DATA, else ./data); holds bcentral.sqlite
              --backups <dir>    where backups go (default: <data>/backups)
              --contract <dir>   where journal.schema.json is (default: $BCENTRAL_CONTRACT, /contract, or the repository's contract/)

            The HTTP server is not in this build (P4-03).

            """;
    }

    private sealed class Options
    {
        public string Data { get; private set; } = Environment.GetEnvironmentVariable(DataVariable) ?? "data";
        public string? Backups { get; private set; }
        public string? Contract { get; private set; }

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
