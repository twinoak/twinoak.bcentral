namespace BCentral.Hub.Core.Store;

// Every statement the store runs, as constants. One place to read the SQL, and the one place a
// test can hold to the rule that every statement on a tenant table names association_id
// (tasks/CONVENTIONS.md, security invariants).
internal static class Sql
{
    // The tables that hold one association's data; a statement on any of them filters on the
    // tenant. meta and schema_migrations are the hub's own and are not listed.
    public static readonly IReadOnlyList<string> TenantTables =
        ["entries", "incidents", "register", "devices", "sessions", "peers", "audit"];

    // --- meta -------------------------------------------------------------------------------

    public const string MetaGet = "SELECT value FROM meta WHERE key = @key";
    public const string MetaPut = "INSERT INTO meta (key, value) VALUES (@key, @value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";

    // --- entries ----------------------------------------------------------------------------

    public const string EntryInsert = """
        INSERT INTO entries (association_id, id, device_id, device_seq, incident_id, type, timestamp, refers_to, counterparty_id, dedupe_key, json)
        VALUES (@association_id, @id, @device_id, @device_seq, @incident_id, @type, @timestamp, @refers_to, @counterparty_id, @dedupe_key, @json)
        """;

    public const string EntryById = "SELECT json FROM entries WHERE association_id = @association_id AND id = @id";

    public const string EntryByDeviceSeq = "SELECT id FROM entries WHERE association_id = @association_id AND device_id = @device_id AND device_seq = @device_seq";

    public const string EntryByDedupeKey = "SELECT json FROM entries WHERE association_id = @association_id AND dedupe_key = @dedupe_key ORDER BY id LIMIT 1";

    public const string EntriesAll = "SELECT json FROM entries WHERE association_id = @association_id ORDER BY device_id, device_seq";

    public const string EntriesForIncident = "SELECT json FROM entries WHERE association_id = @association_id AND incident_id = @incident_id ORDER BY device_id, device_seq";

    public const string EntriesReferringTo = "SELECT json FROM entries WHERE association_id = @association_id AND refers_to = @refers_to ORDER BY device_id, device_seq";

    public const string EntriesForCounterparty = "SELECT json FROM entries WHERE association_id = @association_id AND counterparty_id = @counterparty_id ORDER BY device_id, device_seq";

    public const string EntriesByType = "SELECT json FROM entries WHERE association_id = @association_id AND type = @type ORDER BY device_id, device_seq";

    // One more row than the page asks for tells whether a next page exists.
    public const string EntriesSince = """
        SELECT json FROM entries
        WHERE association_id = @association_id AND device_id = @device_id AND device_seq > @seq
        ORDER BY device_seq
        LIMIT @limit
        """;

    public const string EntriesDeviceKnown = "SELECT 1 FROM entries WHERE association_id = @association_id AND device_id = @device_id LIMIT 1";

    public const string EntriesWatermarks = "SELECT device_id, MAX(device_seq) FROM entries WHERE association_id = @association_id GROUP BY device_id ORDER BY device_id";

    // --- incidents --------------------------------------------------------------------------

    public const string IncidentById = "SELECT json FROM incidents WHERE association_id = @association_id AND id = @id";

    public const string IncidentExists = "SELECT 1 FROM incidents WHERE association_id = @association_id AND id = @id";

    public const string IncidentUpsert = """
        INSERT INTO incidents (association_id, id, updated_at, drill, json)
        VALUES (@association_id, @id, @updated_at, @drill, @json)
        ON CONFLICT (association_id, id) DO UPDATE SET updated_at = excluded.updated_at, drill = excluded.drill, json = excluded.json
        """;

    public const string IncidentsAll = "SELECT json FROM incidents WHERE association_id = @association_id ORDER BY id";

    public const string IncidentsSince = """
        SELECT json FROM incidents
        WHERE association_id = @association_id AND (updated_at, id) > (@updated_at, @id)
        ORDER BY updated_at, id
        LIMIT @limit
        """;

    public const string IncidentsNewest = "SELECT json FROM incidents WHERE association_id = @association_id ORDER BY updated_at DESC, id DESC LIMIT 1";

    // --- register ---------------------------------------------------------------------------

    public const string RegisterById = "SELECT json FROM register WHERE association_id = @association_id AND id = @id";

    public const string RegisterUpsert = """
        INSERT INTO register (association_id, id, public_key, street, updated_at, json)
        VALUES (@association_id, @id, @public_key, @street, @updated_at, @json)
        ON CONFLICT (association_id, id) DO UPDATE SET public_key = excluded.public_key, street = excluded.street, updated_at = excluded.updated_at, json = excluded.json
        """;

    public const string RegisterAll = "SELECT json FROM register WHERE association_id = @association_id ORDER BY id";

    public const string RegisterByPublicKey = "SELECT json FROM register WHERE association_id = @association_id AND public_key = @public_key ORDER BY id";

    public const string RegisterByStreet = "SELECT json FROM register WHERE association_id = @association_id AND street = @street ORDER BY id";

    public const string RegisterSince = """
        SELECT json FROM register
        WHERE association_id = @association_id AND (updated_at, id) > (@updated_at, @id)
        ORDER BY updated_at, id
        LIMIT @limit
        """;

    public const string RegisterNewest = "SELECT json FROM register WHERE association_id = @association_id ORDER BY updated_at DESC, id DESC LIMIT 1";

    // --- devices (rows come with P4-03; the summary already reads them) ----------------------

    public const string DevicesNewest = "SELECT json FROM devices WHERE association_id = @association_id ORDER BY updated_at DESC, device_id DESC LIMIT 1";
}
