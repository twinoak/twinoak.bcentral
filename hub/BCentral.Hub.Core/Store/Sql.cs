namespace BCentral.Hub.Core.Store;

// Every statement the store runs, as constants. One place to read the SQL, and the one place a
// test can hold to the rule that every statement on a tenant table names association_id
// (tasks/CONVENTIONS.md, security invariants).
internal static class Sql
{
    // The tables that hold one association's data; a statement on any of them filters on the
    // tenant. meta and schema_migrations are the hub's own and are not listed.
    public static readonly IReadOnlyList<string> TenantTables =
        ["entries", "incidents", "register", "devices", "sessions", "peers", "audit", "associations", "invitations", "events"];

    // The statements that select a tenant *by* a capability and so cannot filter on one: a
    // login body names a device and no tenant, an enrol body names a code and no tenant, and
    // the CORS allowlist is every peer's origin. TenancyTests asserts this list is exactly these
    // and that nothing else on a tenant table lacks the filter.
    public static readonly IReadOnlyList<string> HubWideStatements =
        [nameof(DeviceByIdAnyTenant), nameof(InvitationsRecentAnyTenant), nameof(InvitationsCountWrongGuessAnyTenant), nameof(PeerUrlsAnyTenant)];

    // --- meta -------------------------------------------------------------------------------

    public const string MetaGet = "SELECT value FROM meta WHERE key = @key";
    public const string MetaPut = "INSERT INTO meta (key, value) VALUES (@key, @value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";
    // Every key under a prefix (P5-04: a removed peer's cursors and watermarks, "peer.<id>.").
    public const string MetaDeletePrefix = "DELETE FROM meta WHERE substr(key, 1, length(@prefix)) = @prefix";

    // --- entries ----------------------------------------------------------------------------

    public const string EntryInsert = """
        INSERT INTO entries (association_id, id, device_id, device_seq, incident_id, type, timestamp, refers_to, counterparty_id, dedupe_key, json)
        VALUES (@association_id, @id, @device_id, @device_seq, @incident_id, @type, @timestamp, @refers_to, @counterparty_id, @dedupe_key, @json)
        """;

    public const string EntryById = "SELECT json FROM entries WHERE association_id = @association_id AND id = @id";

    public const string EntryByDeviceSeq = "SELECT id FROM entries WHERE association_id = @association_id AND device_id = @device_id AND device_seq = @device_seq";

    public const string EntryNewestOfDevice = "SELECT id FROM entries WHERE association_id = @association_id AND device_id = @device_id ORDER BY device_seq DESC LIMIT 1";

    public const string EntryByDedupeKey = "SELECT json FROM entries WHERE association_id = @association_id AND dedupe_key = @dedupe_key ORDER BY id LIMIT 1";

    public const string EntriesAll = "SELECT json FROM entries WHERE association_id = @association_id ORDER BY device_id, device_seq";

    public const string EntriesForIncident = "SELECT json FROM entries WHERE association_id = @association_id AND incident_id = @incident_id ORDER BY device_id, device_seq";

    public const string EntriesReferringTo = "SELECT json FROM entries WHERE association_id = @association_id AND refers_to = @refers_to ORDER BY device_id, device_seq";

    public const string EntriesForCounterparty = "SELECT json FROM entries WHERE association_id = @association_id AND counterparty_id = @counterparty_id ORDER BY device_id, device_seq";

    public const string EntriesByType = "SELECT json FROM entries WHERE association_id = @association_id AND type = @type ORDER BY device_id, device_seq";

    // The entries of one type that refer to an entry of another type (P5-04: the status changes of
    // the points, without reading every status change of every message).
    public const string EntriesByTypeReferringToType = """
        SELECT s.json FROM entries AS s
        JOIN entries AS t ON t.association_id = s.association_id AND t.id = s.refers_to
        WHERE s.association_id = @association_id AND s.type = @type AND t.type = @target_type
        ORDER BY s.device_id, s.device_seq
        """;

    // The newest timestamp of one type per counterparty (P5-04: when each register entry was last
    // heard from), answered from the index entries_by_type_counterparty alone.
    public const string EntriesNewestPerCounterparty = """
        SELECT counterparty_id, MAX(timestamp) FROM entries
        WHERE association_id = @association_id AND type = @type AND counterparty_id IS NOT NULL
        GROUP BY counterparty_id
        """;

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

    // The register's radios (P5-04), off the index register_by_public_key.
    public const string RegisterKeyed = "SELECT json FROM register WHERE association_id = @association_id AND public_key IS NOT NULL ORDER BY id";

    public const string RegisterByPublicKey = "SELECT json FROM register WHERE association_id = @association_id AND public_key = @public_key ORDER BY id";

    public const string RegisterByStreet = "SELECT json FROM register WHERE association_id = @association_id AND street = @street ORDER BY id";

    public const string RegisterSince = """
        SELECT json FROM register
        WHERE association_id = @association_id AND (updated_at, id) > (@updated_at, @id)
        ORDER BY updated_at, id
        LIMIT @limit
        """;

    public const string RegisterNewest = "SELECT json FROM register WHERE association_id = @association_id ORDER BY updated_at DESC, id DESC LIMIT 1";

    // --- devices (P4-03) --------------------------------------------------------------------

    public const string DevicesNewest = "SELECT json FROM devices WHERE association_id = @association_id ORDER BY updated_at DESC, device_id DESC LIMIT 1";

    public const string DeviceUpsert = """
        INSERT INTO devices (association_id, device_id, role, revoked, updated_at, json, public_key)
        VALUES (@association_id, @device_id, @role, @revoked, @updated_at, @json, @public_key)
        ON CONFLICT (association_id, device_id) DO UPDATE SET role = excluded.role, revoked = excluded.revoked, updated_at = excluded.updated_at, json = excluded.json, public_key = excluded.public_key
        """;

    public const string DeviceById = "SELECT json, last_seen_at FROM devices WHERE association_id = @association_id AND device_id = @device_id";

    // The login body names a device and no tenant: the device selects the tenant (HubWideStatements).
    public const string DeviceByIdAnyTenant = "SELECT association_id, json, last_seen_at FROM devices WHERE device_id = @device_id";

    public const string DeviceByPublicKey = "SELECT json FROM devices WHERE association_id = @association_id AND public_key = @public_key LIMIT 1";

    public const string DevicesAll = "SELECT json, last_seen_at FROM devices WHERE association_id = @association_id ORDER BY device_id DESC";

    public const string DevicesSince = """
        SELECT json FROM devices
        WHERE association_id = @association_id AND (updated_at, device_id) > (@updated_at, @id)
        ORDER BY updated_at, device_id
        LIMIT @limit
        """;

    public const string DeviceTouch = "UPDATE devices SET last_seen_at = @last_seen_at WHERE association_id = @association_id AND device_id = @device_id";

    // --- sessions (P4-03) -------------------------------------------------------------------

    public const string SessionInsert = """
        INSERT INTO sessions (association_id, id, device_id, created_at, expires_at, json)
        VALUES (@association_id, @id, @device_id, @created_at, @expires_at, @json)
        """;

    // The session with its device: role and revoked are the device's, read on every request.
    public const string SessionWithDevice = """
        SELECT s.device_id, s.expires_at, s.json, d.json
        FROM sessions s JOIN devices d ON d.association_id = s.association_id AND d.device_id = s.device_id
        WHERE s.association_id = @association_id AND s.id = @id
        """;

    public const string SessionSlide = "UPDATE sessions SET expires_at = @expires_at WHERE association_id = @association_id AND id = @id";

    public const string SessionDelete = "DELETE FROM sessions WHERE association_id = @association_id AND id = @id";

    public const string SessionsDeleteForDevice = "DELETE FROM sessions WHERE association_id = @association_id AND device_id = @device_id";

    public const string SessionsDeleteForRole = """
        DELETE FROM sessions WHERE association_id = @association_id
        AND device_id IN (SELECT device_id FROM devices WHERE association_id = @association_id AND role = @role)
        """;

    public const string SessionsDeleteExpired = "DELETE FROM sessions WHERE association_id = @association_id AND expires_at <= @now";

    public const string SessionLiveForDevice = "SELECT 1 FROM sessions WHERE association_id = @association_id AND device_id = @device_id AND expires_at > @now LIMIT 1";

    // Device.sessions (P5-02): how many live sessions each device holds on this hub.
    public const string SessionsLiveCounts = "SELECT device_id, COUNT(*) FROM sessions WHERE association_id = @association_id AND expires_at > @now GROUP BY device_id";

    // --- associations (P4-03) ---------------------------------------------------------------

    // A new association requires signatures (P4-16; migration 0003 turned the flag on for the
    // ones that existed).
    public const string AssociationInsertIfMissing = """
        INSERT INTO associations (association_id, staff_password_hash, admin_password_hash, require_signatures, created_at, updated_at)
        VALUES (@association_id, @staff_password_hash, @admin_password_hash, 1, @now, @now)
        ON CONFLICT (association_id) DO NOTHING
        """;

    public const string AssociationById = "SELECT staff_password_hash, admin_password_hash, require_signatures, updated_at FROM associations WHERE association_id = @association_id";

    // The flag is association data and travels by newest updatedAt (POST /sync/association,
    // P5-02), so setting it stamps the row like a password change does.
    // The row count says whether there was an association to set it on (`bcentral signatures`).
    public const string AssociationSetRequireSignatures = "UPDATE associations SET require_signatures = @require_signatures, updated_at = @now WHERE association_id = @association_id";

    // Equal updatedAt on both hubs: each keeps its own hashes, and the requirement is on if
    // either has it on. The stamp stays, so the two rows stay equal in time.
    public const string AssociationRequireSignaturesOn = "UPDATE associations SET require_signatures = 1 WHERE association_id = @association_id AND updated_at = @updated_at AND require_signatures = 0";

    public const string AssociationSetStaffHash = "UPDATE associations SET staff_password_hash = @hash, updated_at = @now WHERE association_id = @association_id";

    public const string AssociationSetAdminHash = "UPDATE associations SET admin_password_hash = @hash, updated_at = @now WHERE association_id = @association_id";

    // A peer's association data replaces ours only when it is newer (POST /sync/association,
    // P5-02; the hashes alone since P4-11): the columns and the time in one statement, the row
    // count says whether they were taken.
    public const string AssociationReplaceIfNewer = """
        UPDATE associations SET staff_password_hash = @staff_password_hash, admin_password_hash = @admin_password_hash, require_signatures = @require_signatures, updated_at = @updated_at
        WHERE association_id = @association_id AND updated_at < @updated_at
        """;

    // A hub that holds no hash for a role has no version of its own to defend: it takes the
    // peer's whatever the stamps. The row count says whether that was the case.
    public const string AssociationReplaceIfIncomplete = """
        UPDATE associations SET staff_password_hash = @staff_password_hash, admin_password_hash = @admin_password_hash, require_signatures = @require_signatures, updated_at = @updated_at
        WHERE association_id = @association_id AND (staff_password_hash IS NULL OR admin_password_hash IS NULL)
        """;

    // --- invitations (P4-03) ----------------------------------------------------------------

    public const string InvitationInsert = """
        INSERT INTO invitations (association_id, id, code, role, name, voucher_device_id, for_device_id, created_at, expires_at)
        VALUES (@association_id, @id, @code, @role, @name, @voucher_device_id, @for_device_id, @created_at, @expires_at)
        """;

    // An enrol body names a code and no tenant: the recent codes (open, used, dead or expired
    // within a day) are read hub-wide and compared in constant time; the match selects the
    // tenant and its state decides between enrolment, 410 and a wrong guess (HubWideStatements).
    public const string InvitationsRecentAnyTenant = "SELECT association_id, id, code, role, name, voucher_device_id, expires_at, wrong_guesses, used_at, dead, for_device_id FROM invitations WHERE expires_at > @since";

    public const string InvitationMarkUsed = "UPDATE invitations SET used_at = @used_at WHERE association_id = @association_id AND id = @id";

    // A wrong guess cannot be attributed to a tenant either: every open code counts it, and the
    // sixth kills the code (HubWideStatements).
    public const string InvitationsCountWrongGuessAnyTenant = "UPDATE invitations SET wrong_guesses = wrong_guesses + 1, dead = CASE WHEN wrong_guesses + 1 > @allowed THEN 1 ELSE dead END WHERE used_at IS NULL AND dead = 0";

    // The open codes of one role with who minted each and when it expires, soonest first: what
    // the caps on open invitation codes count (P5-02).
    public const string InvitationsOpen = """
        SELECT voucher_device_id, expires_at FROM invitations
        WHERE association_id = @association_id AND role = @role AND used_at IS NULL AND dead = 0 AND expires_at > @now
        ORDER BY expires_at
        """;

    public const string InvitationsKillOpen = "UPDATE invitations SET dead = 1 WHERE association_id = @association_id AND used_at IS NULL AND dead = 0";

    // --- peers (P4-03) ----------------------------------------------------------------------

    public const string PeerUpsert = """
        INSERT INTO peers (association_id, id, hub_id, url, updated_at, json)
        VALUES (@association_id, @id, @hub_id, @url, @updated_at, @json)
        ON CONFLICT (association_id, id) DO UPDATE SET hub_id = excluded.hub_id, url = excluded.url, updated_at = excluded.updated_at, json = excluded.json
        """;

    public const string PeersAll = "SELECT json FROM peers WHERE association_id = @association_id ORDER BY id";

    public const string PeerById = "SELECT json FROM peers WHERE association_id = @association_id AND id = @id";

    public const string PeerByHubId = "SELECT json FROM peers WHERE association_id = @association_id AND hub_id = @hub_id";

    public const string PeerDelete = "DELETE FROM peers WHERE association_id = @association_id AND id = @id";

    // The CORS allowlist is every paired hub's origin, whatever its tenant (HubWideStatements).
    public const string PeerUrlsAnyTenant = "SELECT url FROM peers";

    // --- audit (P4-03) ----------------------------------------------------------------------

    public const string AuditInsert = """
        INSERT INTO audit (association_id, id, at, event, device_id, voucher_device_id, role, ip, detail)
        VALUES (@association_id, @id, @at, @event, @device_id, @voucher_device_id, @role, @ip, @detail)
        """;

    public const string AuditNewest = "SELECT MAX(id) FROM audit WHERE association_id = @association_id";

    public const string AuditPage = """
        SELECT id, at, event, device_id, voucher_device_id, role, ip, detail FROM audit
        WHERE association_id = @association_id AND id < @before
        ORDER BY id DESC
        LIMIT @limit
        """;

    // --- events (P4-03) ---------------------------------------------------------------------

    public const string EventInsert = "INSERT INTO events (association_id, seq, event, at, data) VALUES (@association_id, @seq, @event, @at, @data)";

    public const string EventsTrim = "DELETE FROM events WHERE association_id = @association_id AND seq <= @below";

    public const string EventsAfter = "SELECT seq, event, at, data FROM events WHERE association_id = @association_id AND seq > @seq ORDER BY seq LIMIT @limit";

    public const string EventsOldest = "SELECT MIN(seq) FROM events WHERE association_id = @association_id";

    // --- the association id travels with the pairing (P5-15) --------------------------------

    // What decides whether a box may take its peer's association id: the entries, incidents and
    // register rows it holds, counted in one statement (one read transaction).
    public const string JournalCounts = """
        SELECT
          (SELECT COUNT(*) FROM entries WHERE association_id = @association_id),
          (SELECT COUNT(*) FROM incidents WHERE association_id = @association_id),
          (SELECT COUNT(*) FROM register WHERE association_id = @association_id)
        """;

    // The adoption re-keys every table that holds a row under the old id (entries, incidents
    // and register hold none, or there is no adoption). A device row carries the id in its JSON
    // too (Device.associationId), so those rows are rewritten one by one.
    public const string AdoptDevicesRead = "SELECT device_id, json FROM devices WHERE association_id = @association_id";

    public const string AdoptDevice = "UPDATE devices SET association_id = @adopted, json = @json WHERE association_id = @association_id AND device_id = @device_id";

    public const string AdoptSessions = "UPDATE sessions SET association_id = @adopted WHERE association_id = @association_id";

    public const string AdoptPeers = "UPDATE peers SET association_id = @adopted WHERE association_id = @association_id";

    public const string AdoptAudit = "UPDATE audit SET association_id = @adopted WHERE association_id = @association_id";

    public const string AdoptAssociationRow = "UPDATE associations SET association_id = @adopted WHERE association_id = @association_id";

    public const string AdoptEvents = "UPDATE events SET association_id = @adopted WHERE association_id = @association_id";

    // A code nobody has used was minted under the old id and goes; the used ones are history.
    public const string AdoptInvitationsDeleteUnused = "DELETE FROM invitations WHERE association_id = @association_id AND used_at IS NULL";

    public const string AdoptInvitations = "UPDATE invitations SET association_id = @adopted WHERE association_id = @association_id";
}
