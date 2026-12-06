using System.Text.Json.Nodes;
using BCentral.Hub.Core.Config;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Core.Validation;
using Microsoft.Data.Sqlite;

namespace BCentral.Hub.Tests;

// What every test starts from: the contract directory found from the test assembly's location,
// the walkthrough example parsed fresh each time (tests mutate their copy), one validator, and
// a store in a temporary directory that is deleted with the test.
public static class Fixtures
{
    public static readonly string ContractDirectory = ContractLocator.Resolve(null);

    // The lazily shared validator: compiling the schema once per test run is enough.
    public static readonly SchemaValidator Validator = SchemaValidator.Load(ContractDirectory);

    // The walkthrough's tenant and the ids its tests read like the walkthrough.
    public const string Tenant = "01JEJ00000000000000000GVF1";
    public const string OtherTenant = "01JEJ00000000000000000GVF2";
    public const string Device = "01JB8ZK3QX9V2M4N6P8R0T2W4Y";
    public const string Incident = "01JB8ZK3QX9V2M4N6P8R0T2W4Z";
    public const string Hans = "01JB8ZK3QX9V2M4N6P8R0T2W50";

    public static class W
    {
        public const string Order1 = "01JB8ZK3QX9V2M4N6P8R0T2W51";
        public const string Order1Pending = "01JB8ZK3QX9V2M4N6P8R0T2W52";
        public const string Order1Sent = "01JB8ZK3QX9V2M4N6P8R0T2W53";
        public const string Order1Delivered = "01JB8ZK3QX9V2M4N6P8R0T2W54";
        public const string FreeTextIn = "01JB8ZK3QX9V2M4N6P8R0T2W57";
        public const string Note = "01JB8ZK3QX9V2M4N6P8R0T2W58";
        public const string Courier2 = "01JB8ZK3QX9V2M4N6P8R0T2W59";
        public const string Courier2Point = "01JB8ZK3QX9V2M4N6P8R0T2W60";
        public const string Courier2PointClosed = "01JB8ZK3QX9V2M4N6P8R0T2W61";
        public const string NoteCorrection = "01JB8ZK3QX9V2M4N6P8R0T2W62";
        public const string IncidentClosed = "01JB8ZK3QX9V2M4N6P8R0T2W63";
        // P4-14: Hans assigned to the courier record's point (19:10:30), and his message at
        // 19:12 tagged with it. Appended after the closing (deviceSeq 12 and 13) so the ids
        // above stand.
        public const string HansAssigned = "01JB8ZK3QX9V2M4N6P8R0T2W64";
        public const string TaggedIn = "01JB8ZK3QX9V2M4N6P8R0T2W65";
    }

    public static string WalkthroughPath => Path.Combine(ContractDirectory, "examples", "walkthrough.json");

    public static JsonObject Walkthrough()
    {
        return Fields.ParseObject(File.ReadAllText(WalkthroughPath));
    }

    public static IReadOnlyList<JsonObject> WalkthroughEntries()
    {
        return Walkthrough()["entries"]!.AsArray().Select(node => (JsonObject)node!).ToList();
    }

    public static JsonObject WalkthroughEntry(string id)
    {
        return WalkthroughEntries().First(entry => Fields.String(entry, "id") == id);
    }

    public static IReadOnlyList<Entry> WalkthroughParsed()
    {
        return Entry.From(WalkthroughEntries());
    }

    // Fixture ids: 26 characters, unique per n, sorting in the order of n.
    public static string Id(int n)
    {
        return "01JB8ZK3QX9V2M4N6P8R0T3" + Base32(n).PadLeft(3, '0');
    }

    private static string Base32(int n)
    {
        const string alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        var text = "";
        do
        {
            text = alphabet[n % 32] + text;
            n /= 32;
        }
        while (n > 0);
        return text;
    }

    public static JsonObject Envelope(string deviceId, IEnumerable<JsonObject> incidents, IEnumerable<JsonObject> register, IEnumerable<JsonObject> entries)
    {
        return new JsonObject
        {
            ["format"] = Envelopes.Format,
            ["version"] = Envelopes.Version,
            ["deviceId"] = deviceId,
            ["exportedAt"] = "2026-10-28T19:30:00Z",
            ["incidents"] = new JsonArray(incidents.Select(Fields.Clone).ToArray<JsonNode>()),
            ["register"] = new JsonArray(register.Select(Fields.Clone).ToArray<JsonNode>()),
            ["entries"] = new JsonArray(entries.Select(Fields.Clone).ToArray<JsonNode>()),
        };
    }
}

// A store in its own temporary directory, gone when the test is.
public sealed class TempStore : IDisposable
{
    public TempStore()
    {
        Directory = Path.Combine(Path.GetTempPath(), "bcentral-test-" + Guid.NewGuid().ToString("N"));
        Store = SqliteStore.OpenInDirectory(Directory, Fixtures.Validator);
    }

    public string Directory { get; }
    public SqliteStore Store { get; }

    // Opens the same file again, as a restart would.
    public SqliteStore Reopen()
    {
        return SqliteStore.Open(Store.Path, Fixtures.Validator);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // A pooled handle may still be closing on Windows; the temp directory is cleaned up
            // by the OS eventually and the test has passed or failed already.
        }
    }
}
