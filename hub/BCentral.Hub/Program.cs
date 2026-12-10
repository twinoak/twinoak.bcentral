// The hub executable: with no command it serves (the container's entry point); the commands work
// on the store directly — `backup` (a dated copy under the data directory's backups/), `identity`
// (the hub's own deviceId), `hash-password` (a PBKDF2 hash for the environment), `box add <short>`
// (a hub pairing code for the box of that name), `box revoke <short>` (the lost box's hub device
// revoked, as DELETE /admin/devices/{id} would, and its peer row removed), `box list`, and
// `verify <export.json>` (every signature of an export checked against the devices in it, P4-16;
// `verify --store` checks the hub's own journal), and `signatures on|off` (the association's
// requireSignatures flag, P5-10).

using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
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
            try
            {
                var app = HubHost.Build(args.Length == 0 ? args : args[1..]);
                app.Run();
                return 0;
            }
            catch (StoreTooNewException error)
            {
                // An older hub on a newer store (P5-11): one clear line, not a stack trace.
                stderr.WriteLine(error.Message);
                return 1;
            }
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
                case "backup-info":
                    {
                        // P5-12: what the journal holds, for the agent's hourly decision.
                        var store = OpenStore(Options.Parse(args.Skip(1)));
                        var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
                        stdout.WriteLine(Fields.Serialize(BCentral.Hub.Box.StickBackup.Info(store, home)));
                        return 0;
                    }
                case "backup-set":
                    {
                        // P5-12: the files of one copy for the stick, into a directory.
                        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
                        {
                            stderr.WriteLine("usage: bcentral backup-set <directory>   [--data <dir>] [--contract <dir>]");
                            return 2;
                        }
                        var store = OpenStore(Options.Parse(args.Skip(2)));
                        var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
                        stdout.WriteLine(Fields.Serialize(BCentral.Hub.Box.StickBackup.WriteSet(store, home, args[1], DateTimeOffset.UtcNow)));
                        return 0;
                    }
                case "takeover":
                    return TakeoverCommand.Run(args, stdout, stderr);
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
                    return Boxes.Run(args, stdout, stderr);
                case "verify":
                    return Verify.Run(args, stdout, stderr, stdin);
                case "signatures":
                    return SignatureSwitch.Run(args, stdout, stderr);
                default:
                    stderr.WriteLine($"unknown command '{args[0]}'");
                    stderr.Write(Usage());
                    return 2;
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or FileNotFoundException or InvalidOperationException or StoreBusyException)
        {
            // A store that stayed busy (P5-26) is one line and exit 1 too: nothing of the write
            // that was refused is stored, and the command is run again.
            stderr.WriteLine(error.Message);
            return 1;
        }
    }

    internal static SqliteStore OpenStore(Options options)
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
              backup-info            print what the journal holds as one JSON line: counts, every device's highest
                                     deviceSeq and the change marker (the box agent's hourly question)
              backup-set <dir>       write the files of one stick backup into <dir>: store.sqlite (integrity-checked),
                                     journal-export.json (the export's envelope, for `verify`) and info.json
              takeover --backup-at <time> [--name <box>]
                                     on a store restored from a backup, the hub not running: mint a new hubId and
                                     signing key, revoke the old hub device and keep its key for one announcement
                                     to the internet hub; prints {previousHubId, hubId}
              identity               print this hub's deviceId (minted on first start)
              hash-password          read a password from stdin and print its PBKDF2 hash for BCENTRAL_*_PASSWORD_HASH
              box add <short>        print a one-time pairing code (24 h) for the box named <short>; run on the internet hub
              box revoke <short>     revoke the lost box's hub device (its sessions die, nothing it signs is accepted) and forget it as a peer
              box list               the paired boxes, the pending pairing codes and the revoked boxes
              verify <export.json>   check every entry's signature against the devices in the export (- reads stdin);
                                     with --data the hub's own devices are consulted too; exit 0 when every entry verifies
              verify --store         the same check over this hub's own journal and devices
              signatures on|off      whether this association's hubs refuse an unsigned entry (on from the start);
                                     off lets a client that cannot sign push, and reaches the paired hubs in their next round

            options
              --data <dir>       the data directory (default: $BCENTRAL_DATA, else ./data); holds bcentral.sqlite
              --backups <dir>    where backups go (default: <data>/backups)
              --contract <dir>   where the contract files are (default: $BCENTRAL_CONTRACT, /contract, or the repository's contract/)

            The server is configured by environment variables (deploy/README.md).

            """;
    }

    internal sealed class Options
    {
        public string Data { get; private set; } = Environment.GetEnvironmentVariable(DataVariable) ?? "data";
        // Whether --data was given on the command line (verify opens the store only then).
        public bool DataGiven { get; private set; }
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
                        options.DataGiven = true;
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

// `bcentral box add|revoke|list`: the internet hub's side of a box's life (deploy/box-add.sh and
// box-remove.sh call these over ssh). A box is the peer row the pairing enrolment made under
// https://<short>.box.<domain> and the hub-role device that row names — since P5-02 the box's
// own hubId, the one row its entries carry, so `box revoke` refuses what the box signs as well
// as its logins.
internal static class Boxes
{
    private const string NamePattern = "^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?(?![\\s\\S])";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var sub = args.Length > 1 ? args[1] : "";
        switch (sub)
        {
            case "add":
            case "revoke":
                {
                    if (args.Length < 3)
                    {
                        stderr.WriteLine($"usage: bcentral box {sub} <short> [--data <dir>] [--contract <dir>]");
                        return 2;
                    }
                    var name = args[2];
                    if (!System.Text.RegularExpressions.Regex.IsMatch(name, NamePattern))
                    {
                        stderr.WriteLine($"the box name must match {NamePattern} (BoxName in the contract)");
                        return 1;
                    }
                    var store = Cli.OpenStore(Cli.Options.Parse(args.Skip(3)));
                    var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
                    return sub == "add" ? Add(store, home, name, stdout, stderr) : Revoke(store, home, name, stdout, stderr);
                }
            case "list":
                {
                    var store = Cli.OpenStore(Cli.Options.Parse(args.Skip(2)));
                    var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
                    return List(store, home, stdout);
                }
            default:
                stderr.WriteLine("usage: bcentral box add <short> | box revoke <short> | box list   [--data <dir>] [--contract <dir>]");
                return 2;
        }
    }

    private static string Domain()
    {
        var domain = Environment.GetEnvironmentVariable("BCENTRAL_DOMAIN");
        return string.IsNullOrWhiteSpace(domain) ? "bcentral.dk" : domain;
    }

    private static string BoxUrl(string name)
    {
        return $"https://{name}.box.{Domain()}";
    }

    private static int Add(SqliteStore store, string home, string name, TextWriter stdout, TextWriter stderr)
    {
        // A pairing code's lifetime is the contract's (Limits.PairingLifetime); the options are
        // the staff codes' and the defaults are right here.
        var invitations = new Invitations(store, TimeProvider.System, new RateLimits(), new HubOptions());
        var (code, expiresAt) = invitations.MintPairing(home, name);
        stdout.WriteLine(code);
        stderr.WriteLine($"pairing code for box '{name}' in association {home}, valid until {Timestamps.Wire(expiresAt)}, single use");
        return 0;
    }

    // What DELETE /admin/devices/{id} does for the box's hub device — revoked, with the audit
    // row — plus the peer row, so the lost box's name leaves the CORS allowlist and /auth/me's
    // hubs. The session rows are left as the route leaves them: the running hub reads the device
    // on the box's next request and answers 401 device_revoked (removing them then), and closes
    // its streams on their next heartbeat (Sessions.Resolve, StillValid).
    private static int Revoke(SqliteStore store, string home, string name, TextWriter stdout, TextWriter stderr)
    {
        var url = BoxUrl(name);
        var peer = store.Peers(home).FirstOrDefault(p => Fields.String(p, "url") == url);
        if (peer is null)
        {
            stderr.WriteLine($"no box '{name}' is paired with this hub ({url}); `bcentral box list` shows the boxes");
            return 1;
        }
        var deviceId = Fields.RequireString(peer, "hubId");
        var now = DateTimeOffset.UtcNow;
        var row = store.Device(home, deviceId);
        if (row is not null && !Devices.IsRevoked(row.Device))
        {
            var revoked = Devices.Revoked(row.Device, now);
            store.UpsertDevice(home, revoked, DeviceKeys.Thumbprint(Devices.PublicKey(revoked)));
            store.AppendAudit(home, AuditEvents.DeviceRevoked, now, deviceId, role: Roles.Hub, detail: "by cli: box revoke " + name);
        }
        store.DeletePeer(home, Fields.RequireString(peer, "id"));
        store.AppendAudit(home, AuditEvents.PeerRemoved, now, deviceId, detail: Fields.RequireString(peer, "id"));
        stdout.WriteLine($"revoked box '{name}': hub device {deviceId} is revoked (its sessions are gone, nothing it signs is accepted) and {url} is no longer a peer");
        return 0;
    }

    private static int List(SqliteStore store, string home, TextWriter stdout)
    {
        var now = DateTimeOffset.UtcNow;
        var suffix = ".box." + Domain();
        var boxes = store.Peers(home).Where(p => Fields.String(p, "role") == HubOptions.RoleBox).OrderBy(p => Fields.String(p, "url"), StringComparer.Ordinal).ToList();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var peer in boxes)
        {
            var deviceId = Fields.RequireString(peer, "hubId");
            listed.Add(deviceId);
            var url = Fields.RequireString(peer, "url");
            var name = url.StartsWith("https://", StringComparison.Ordinal) && url.EndsWith(suffix, StringComparison.Ordinal) ? url["https://".Length..^suffix.Length] : url;
            var device = store.Device(home, deviceId);
            var state = device is null ? "no device" : Devices.IsRevoked(device.Device) ? "revoked" : "active";
            var seen = device?.LastSeenAt ?? "never";
            stdout.WriteLine($"box      {name,-16} {deviceId}  paired {Fields.String(peer, "pairedAt")}  {state}  last seen {seen}");
        }
        foreach (var code in store.RecentInvitations(now).Where(i => i.Role == Roles.Hub && i.AssociationId == home && !i.Used && !i.Dead && i.ExpiresAt > now).OrderBy(i => i.ExpiresAt))
        {
            stdout.WriteLine($"pending  {code.Name,-16} pairing code expires {Timestamps.Wire(code.ExpiresAt)}");
        }
        foreach (var row in store.AllDevices(home).Where(d => Devices.Role(d.Device) == Roles.Hub && Devices.IsRevoked(d.Device) && !listed.Contains(Fields.RequireString(d.Device, "deviceId"))))
        {
            stdout.WriteLine($"revoked  {Fields.RequireString(row.Device, "name"),-16} {Fields.RequireString(row.Device, "deviceId")}  revoked {Fields.String(row.Device, "revokedAt")}");
        }
        if (boxes.Count == 0)
        {
            stdout.WriteLine("no box is paired with this hub");
        }
        return 0;
    }
}

// `bcentral verify <export.json> | - | --store` (P4-16): the journal shown to be the work of the
// devices it names and nothing else. An export is validated against the contract's schema, then
// every entry's signature is checked against the keys of the devices the export carries
// (`devices`, written by the app from the hub's device list; current and previous keys alike)
// and, with --data, the hub's own devices; --store checks the hub's own journal. The report is
// one line per device, one per failing entry (its id, device and deviceSeq — never a text or a
// signature), one per gap in a device's deviceSeq run, and the verdict. Exit 0 when every entry
// carries a signature that verifies against a known device, 1 otherwise, 2 for usage.
internal static class Verify
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin)
    {
        if (args.Length < 2)
        {
            stderr.WriteLine("usage: bcentral verify <export.json> | - | --store   [--data <dir>] [--contract <dir>]");
            return 2;
        }
        var target = args[1];
        var options = Cli.Options.Parse(args.Skip(2));
        if (target == "--store")
        {
            var store = Cli.OpenStore(options);
            var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
            var report = JournalVerifier.Verify(store.AllEntries(home), store.AllDevices(home).Select(row => row.Device));
            stderr.WriteLine($"the journal of association {home} on this hub, {report.Entries} entries");
            return Print(report, stdout);
        }

        string text;
        try
        {
            text = target == "-" ? stdin.ReadToEnd() : File.ReadAllText(target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"cannot read {target}: {error.Message}");
            return 1;
        }
        JsonObject envelope;
        try
        {
            envelope = Fields.ParseObject(text);
        }
        catch (JsonException error)
        {
            stderr.WriteLine($"{target} is not JSON: {error.Message}");
            return 1;
        }
        var validator = SchemaValidator.Load(options.Contract);
        var failure = validator.Check(SchemaShape.Envelope, envelope);
        if (failure is not null)
        {
            stderr.WriteLine($"{target} is not a journal export: {failure}");
            return 1;
        }
        var entries = envelope["entries"]!.AsArray().OfType<JsonObject>().ToList();
        var devices = new List<JsonObject>();
        if (options.DataGiven)
        {
            // The hub's rows first, so a device the export names wins when both carry it.
            var store = Cli.OpenStore(options);
            var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
            devices.AddRange(store.AllDevices(home).Select(row => row.Device));
        }
        if (envelope["devices"] is JsonArray carried)
        {
            devices.AddRange(carried.OfType<JsonObject>());
        }
        stderr.WriteLine($"{target}: exported by device {Fields.String(envelope, "deviceId")} at {Fields.String(envelope, "exportedAt")}, {entries.Count} entries, {devices.Count} device keys to check against");
        return Print(JournalVerifier.Verify(entries, devices), stdout, IsScoped(envelope));
    }

    // An export whose incidents are all drills is the app's export of a drill (P1-05): the
    // devices' other entries — the real incidents' — are not in the file, and their numbers
    // show as gaps. No incident at all says nothing about scope.
    private static bool IsScoped(JsonObject envelope)
    {
        var incidents = envelope["incidents"]!.AsArray().OfType<JsonObject>().ToList();
        return incidents.Count > 0 && incidents.All(incident => Fields.Boolean(incident, "drill") == true);
    }

    private static int Print(JournalVerifier.Report report, TextWriter stdout, bool scopedExport = false)
    {
        foreach (var line in report.Lines(scopedExport))
        {
            stdout.WriteLine(line);
        }
        return report.Ok ? 0 : 1;
    }
}

// `bcentral signatures on|off` (P5-10; P4-16 left the switch as a store call): whether the
// association refuses an unsigned entry (`signature_required`). On from the start; `off` is for
// an operator who must take the entries of a client that cannot sign. The change is stamped
// like a password change, so a running hub obeys it on the next push and the paired hubs take
// it in their next round (POST /sync/association: the newest version wins) — it is the
// association's switch, not this hub's. A signature that is present must verify either way.
// Audited as `signatures_changed`.
internal static class SignatureSwitch
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 2 || args[1] is not ("on" or "off"))
        {
            stderr.WriteLine("usage: bcentral signatures on|off   [--data <dir>] [--contract <dir>]");
            return 2;
        }
        var required = args[1] == "on";
        var store = Cli.OpenStore(Cli.Options.Parse(args.Skip(2)));
        var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
        var now = DateTimeOffset.UtcNow;
        if (!store.SetRequireSignatures(home, required, now))
        {
            stderr.WriteLine($"association {home} has no row in this store yet; start the hub once, then run this again");
            return 1;
        }
        store.AppendAudit(home, AuditEvents.SignaturesChanged, now, detail: (required ? "on" : "off") + " by cli");
        stdout.WriteLine(required
            ? $"signatures on: association {home} refuses an unsigned entry (signature_required); the paired hubs follow in their next round"
            : $"signatures off: association {home} takes unsigned entries; a signature that is present must still verify; the paired hubs follow in their next round");
        return 0;
    }
}

// `bcentral takeover --backup-at <time> [--name <box>]` (P5-12): run by the box agent on the
// store it has just restored onto a spare box, before the hub starts. The rotation itself is
// Takeover.Run; a second run for the same copy changes nothing.
internal static class TakeoverCommand
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? backupAt = null;
        string? name = null;
        var rest = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] is "--backup-at" or "--name")
            {
                if (i + 1 >= args.Length)
                {
                    stderr.WriteLine($"{args[i]} needs a value");
                    return 2;
                }
                if (args[i] == "--backup-at")
                {
                    backupAt = args[i + 1];
                }
                else
                {
                    name = args[i + 1];
                }
                i++;
            }
            else
            {
                rest.Add(args[i]);
            }
        }
        if (backupAt is null || !Timestamps.TryParse(backupAt, out var copyTime))
        {
            stderr.WriteLine("usage: bcentral takeover --backup-at <time> [--name <box>]   [--data <dir>] [--contract <dir>]");
            return 2;
        }
        var store = Cli.OpenStore(Cli.Options.Parse(rest));
        var home = store.HomeAssociationId(Environment.GetEnvironmentVariable("BCENTRAL_ASSOCIATION_ID"));
        var hubName = name ?? Environment.GetEnvironmentVariable("BCENTRAL_NAME") ?? "box";
        var result = BCentral.Hub.Box.Takeover.Run(store, home, hubName, DateTimeOffset.UtcNow, Timestamps.Wire(copyTime));
        stdout.WriteLine(Fields.Serialize(new JsonObject { ["previousHubId"] = result.PreviousHubId, ["hubId"] = result.HubId }));
        stderr.WriteLine($"hub {result.PreviousHubId} is taken over by {result.HubId} from the backup of {Timestamps.Wire(copyTime)}; the old hub device is revoked here, and the internet hub hears of it in the next round");
        return 0;
    }
}

// WebApplicationFactory<Program> in the tests finds the entry point through this type.
public partial class Program
{
}
