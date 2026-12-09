using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Radio;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace BCentral.Hub.Tests.Http;

// P5-15: the association id travels with the pairing. Two real hubs in process, each with the
// id it minted at its first start: a box that holds no journal takes the internet hub's id in
// POST /peers/pair — its devices, sessions and audit rows with it — and a round then carries an
// entry each way; a box that holds one entry, one incident or one register row is refused with
// both ids, its store byte for byte what it was and the code unspent; a fault inside the
// adoption's transaction leaves the old id.
public sealed class AssociationAdoptionTests
{
    private const string InternetUrl = "https://hub.bcentral.dk";
    private readonly ITestOutputHelper output;

    public AssociationAdoptionTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    // Neither hub is given an id: each mints its own, as a deployed pair does.
    private static HubFixture InternetHub()
    {
        return new HubFixture(HubOptions.RoleInternet, name: "hub", extra: new Dictionary<string, string> { ["BCENTRAL_PUBLIC_URL"] = InternetUrl });
    }

    private static HubFixture Box(HubFixture internet, string mode = HubOptions.ModeOperational)
    {
        return new HubFixture(HubOptions.RoleBox, mode, name: "gvf") { PeerTarget = internet };
    }

    private static string PairingCode(HubFixture internet)
    {
        return internet.Services.GetRequiredService<Invitations>().MintPairing(internet.HomeAssociationId, "gvf").Code;
    }

    private static JsonObject Incident(string id, string name, string deviceId, string at)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["createdAt"] = at,
            ["clockTrust"] = ClockTrusts.Manual,
            ["createdOnDevice"] = deviceId,
            ["updatedAt"] = at,
            ["createdBy"] = "Thomas",
        };
    }

    private static JsonObject Contact(string id, string label, string deviceId, string at)
    {
        return new JsonObject
        {
            ["id"] = id,
            ["label"] = label,
            ["createdAt"] = at,
            ["createdOnDevice"] = deviceId,
            ["updatedAt"] = at,
        };
    }

    private static JsonObject Note(string deviceId, long seq, string incidentId, string text, string at)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = deviceId,
            ["deviceSeq"] = seq,
            ["incidentId"] = incidentId,
            ["timestamp"] = at,
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }

    // Every row of every table of the store file, in a fixed order, as text: what "the store is
    // what it was" is compared on. Blobs as hex, NULL as a word, one line per row.
    private static string Dump(HubFixture hub)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = hub.Store.Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        var tables = new List<string>();
        using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            using var names = list.ExecuteReader();
            while (names.Read())
            {
                tables.Add(names.GetString(0));
            }
        }
        var text = new StringBuilder();
        foreach (var table in tables)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\" ORDER BY rowid";
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                text.Append(table);
                for (var column = 0; column < rows.FieldCount; column++)
                {
                    var value = rows.GetValue(column);
                    text.Append('\t').Append(value switch
                    {
                        DBNull => "NULL",
                        byte[] bytes => Convert.ToHexString(bytes),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                }
                text.Append('\n');
            }
        }
        return text.ToString();
    }

    private static string Sha256(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static int Rows(string dump, string table)
    {
        return dump.Split('\n').Count(line => line.StartsWith(table + "\t", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_fresh_box_takes_the_internet_hubs_id_keeps_its_devices_and_then_syncs_both_ways()
    {
        using var internet = InternetHub();
        using var box = Box(internet);
        var internetAdmin = internet.NewClient();
        await internetAdmin.EnrollWithAdminPassword("laptop at home");
        var theirs = internet.HomeAssociationId;

        // The first device came in right after the wizard, and it let a second one in; a third
        // code is still open when the admin pairs under Settings → Box.
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("laptop at the table");
        var ours = box.HomeAssociationId;
        Assert.NotEqual(theirs, ours);
        Assert.Equal(ours, admin.AssociationId);
        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite(), "Anne's iPad");
        var unusedCode = await admin.Invite();
        await using var stream = await SseReader.Open(staff);
        var cookieBefore = admin.Cookie;

        // Before a code is typed: the two ids, and that this box would take the other.
        var previewed = await admin.Post("/peers/pair/preview", new JsonObject { ["url"] = InternetUrl });
        Assert.Equal(HttpStatusCode.OK, previewed.StatusCode);
        var preview = await HubClient.Json(previewed);
        Assert.Equal(ours, Fields.String(preview, "ours"));
        Assert.Equal(theirs, Fields.String(preview, "theirs"));
        Assert.True(preview["adoptable"]!.GetValue<bool>());
        Assert.False(preview["alreadyPaired"]!.GetValue<bool>());
        Assert.Equal("hub", Fields.String(preview, "name"));
        Assert.Equal(internet.HubId, Fields.String(preview, "hubId"));
        Assert.Equal(ours, box.HomeAssociationId);
        var notAdmin = await staff.Post("/peers/pair/preview", new JsonObject { ["url"] = InternetUrl });
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin.StatusCode);

        var paired = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = PairingCode(internet) });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        var peer = await HubClient.Json(paired);
        Assert.True(peer["associationAdopted"]!.GetValue<bool>());
        Assert.True(((JsonObject)peer["lastAttempt"]!)["ok"]!.GetValue<bool>(), Fields.Serialize(peer));

        // Equal ids: the holder, the identity document, the store's own row, the internet hub's.
        Assert.Equal(theirs, box.HomeAssociationId);
        Assert.Equal(theirs, internet.HomeAssociationId);
        var identity = await HubClient.Json(await box.NewClient().Get("/.well-known/bcentral-hub.json"));
        Assert.Equal(theirs, Fields.String(identity, "associationId"));
        Assert.Equal(new[] { ours }, box.Store.FormerAssociationIds());
        // BCENTRAL_ASSOCIATION_ID chooses an id before the first start: a box started again
        // with the id it has left is not a misconfiguration, any other id still is.
        Assert.Equal(theirs, box.Store.HomeAssociationId(null));
        Assert.Equal(theirs, box.Store.HomeAssociationId(ours));
        Assert.Throws<InvalidOperationException>(() => box.Store.HomeAssociationId(Ulids.New()));

        // Every row is under the new id and none under the old: the devices with their ids and
        // keys (and the id inside the row), the association's own row, the peer, the audit rows.
        Assert.Empty(box.Store.AllDevices(ours));
        Assert.Null(box.Store.Association(ours));
        Assert.Empty(box.Store.Peers(ours));
        Assert.Empty(box.Store.AuditPage(ours, null, 50));
        var devices = box.Store.AllDevices(theirs);
        foreach (var id in new[] { admin.DeviceId!, staff.DeviceId!, box.HubId })
        {
            var row = Assert.Single(devices, d => Fields.String(d.Device, "deviceId") == id);
            Assert.Equal(theirs, Fields.String(row.Device, "associationId"));
        }
        Assert.NotNull(box.Store.Association(theirs));
        Assert.Single(box.Store.Peers(theirs));
        Assert.Null(box.Store.Peer(theirs, Fields.RequireString(peer, "id"))!["associationAdopted"]);

        // The audit row, under the new id, with both; the rows written before came along.
        var audit = (await HubClient.Json(await admin.Get("/admin/audit?limit=50")))["rows"]!.AsArray().Select(r => (JsonObject)r!).ToList();
        var adoptedRow = Assert.Single(audit, r => Fields.String(r, "event") == AuditEvents.AssociationAdopted);
        Assert.Equal($"from {ours} to {theirs}", Fields.String(adoptedRow, "detail"));
        Assert.Equal(admin.DeviceId, Fields.String(adoptedRow, "deviceId"));
        Assert.Contains(audit, r => Fields.String(r, "event") == AuditEvents.Enrolled && Fields.String(r, "deviceId") == staff.DeviceId);
        Assert.Contains(audit, r => Fields.String(r, "event") == AuditEvents.PeerPaired);

        // The enrolled devices keep their sessions — the cookie still names the old id — and
        // their keys: the admin is who it was, and the iPad logs in again by challenge-response.
        Assert.Equal(cookieBefore, admin.Cookie);
        Assert.StartsWith(Sessions.CookieName + "=" + ours + ".", admin.Cookie, StringComparison.Ordinal);
        var me = await HubClient.Json(await admin.Get("/auth/me"));
        Assert.True(me["authenticated"]!.GetValue<bool>());
        Assert.Equal(admin.DeviceId, Fields.String(me, "deviceId"));
        Assert.Equal(theirs, Fields.String(me, "associationId"));
        Assert.True((await HubClient.Json(await staff.Get("/auth/me")))["authenticated"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.NoContent, (await staff.Post("/auth/logout")).StatusCode);
        var again = await staff.LoginOrThrow(HubFixture.StaffPassword);
        Assert.Equal(theirs, Fields.String(again, "associationId"));
        Assert.Equal(staff.DeviceId, Fields.String(again, "deviceId"));

        // The stream that was open under the old id is closed; the code nobody used is gone.
        while (await stream.Next() is not null)
        {
        }
        var late = await box.NewClient().Post("/auth/enroll", new JsonObject { ["code"] = unusedCode, ["deviceName"] = "late", ["publicKey"] = box.NewClient().Jwk });
        Assert.Equal(HttpStatusCode.Forbidden, late.StatusCode);
        Assert.Equal(ErrorCodes.BadCode, await HubClient.Code(late));

        // The internet hub changed nothing of its own and holds the box as it holds any box.
        Assert.Equal(Roles.Hub, Devices.Role(internet.Store.Device(theirs, box.HubId)!.Device));
        Assert.Equal(box.HubId, Fields.String(Assert.Single(internet.Store.Peers(theirs)), "hubId"));

        // A second look: equal ids now, and paired.
        var after = await HubClient.Json(await admin.Post("/peers/pair/preview", new JsonObject { ["url"] = InternetUrl }));
        Assert.Equal(Fields.String(after, "ours"), Fields.String(after, "theirs"));
        Assert.True(after["alreadyPaired"]!.GetValue<bool>());

        // A round carries an entry each way. The pairing pushed the box's hashes, which logged
        // the roles out on the internet hub (P4-11): the admin at home logs in again.
        await internetAdmin.LoginOrThrow(HubFixture.AdminPassword);
        var homeIncident = Ulids.New();
        var homePush = await internetAdmin.Push(Fixtures.Envelope(internetAdmin.DeviceId!,
            [Incident(homeIncident, "Fra hjemmet", internetAdmin.DeviceId!, "2026-12-09T09:00:00Z")], [],
            [Note(internetAdmin.DeviceId!, 1, homeIncident, "hjemme", "2026-12-09T09:01:00Z")]));
        Assert.Empty(homePush["rejected"]!.AsArray());
        var tableIncident = Ulids.New();
        var tablePush = await admin.Push(Fixtures.Envelope(admin.DeviceId!,
            [Incident(tableIncident, "Ved bordet", admin.DeviceId!, "2026-12-09T10:00:00Z")], [],
            [Note(admin.DeviceId!, 1, tableIncident, "bord", "2026-12-09T10:01:00Z")]));
        Assert.Empty(tablePush["rejected"]!.AsArray());
        Assert.Equal(2, tablePush["accepted"]!.GetValue<int>());
        box.SetUplink(true);
        await Wait.Until(
            () => box.Store.AllEntries(theirs).Count == 2 && internet.Store.AllEntries(theirs).Count == 2,
            "a round that carries an entry each way",
            () => $"box {box.Store.AllEntries(theirs).Count}, internet {internet.Store.AllEntries(theirs).Count}, peer {Fields.Serialize(box.Store.Peers(theirs)[0])}");
        Assert.NotNull(box.Store.Incident(theirs, homeIncident));
        Assert.NotNull(internet.Store.Incident(theirs, tableIncident));
        Assert.NotNull(internet.Store.Device(theirs, admin.DeviceId!));
        Assert.Empty(box.Store.AllEntries(ours));
    }

    // The wizard pairs in setup mode, with the setup session: no device is enrolled yet, and the
    // audit row names none.
    [Fact]
    public async Task The_wizards_setup_session_pairs_a_fresh_box_into_the_internet_hubs_association()
    {
        using var internet = InternetHub();
        using var box = Box(internet, HubOptions.ModeSetup);
        _ = internet.NewClient();
        var theirs = internet.HomeAssociationId;
        var wizard = box.NewClient();
        var ours = box.HomeAssociationId;
        File.WriteAllText(Path.Combine(box.DataDirectory, "status.json"), Fields.Serialize(new JsonObject
        {
            ["mode"] = HubOptions.ModeSetup,
            ["at"] = Timestamps.Wire(box.Clock.Now),
            ["presence"] = new JsonObject { ["open"] = true, ["until"] = Timestamps.Wire(box.Clock.Now + TimeSpan.FromMinutes(10)) },
        }));
        var login = await wizard.Post("/auth/login", new JsonObject { ["setupPassword"] = HubFixture.SetupPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(ours, Fields.String(await HubClient.Json(login), "associationId"));

        var paired = await wizard.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = PairingCode(internet) });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        Assert.True((await HubClient.Json(paired))["associationAdopted"]!.GetValue<bool>());
        Assert.Equal(theirs, box.HomeAssociationId);
        // The setup session is the box's own and follows the id.
        Assert.Equal(theirs, Fields.String(await HubClient.Json(await wizard.Get("/auth/me")), "associationId"));
        var row = Assert.Single(box.Store.AuditPage(theirs, null, 50), r => Fields.String(r, "event") == AuditEvents.AssociationAdopted);
        Assert.Null(row["deviceId"]);
        Assert.Equal($"from {ours} to {theirs}", Fields.String(row, "detail"));
        // The preview is the admin's, in operational mode.
        var previewed = await wizard.Post("/peers/pair/preview", new JsonObject { ["url"] = InternetUrl });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, previewed.StatusCode);
    }

    [Theory]
    [InlineData("entry")]
    [InlineData("incident")]
    [InlineData("register")]
    public async Task A_box_that_holds_one_journal_row_keeps_its_id_and_its_store_and_the_code(string held)
    {
        using var internet = InternetHub();
        using var box = Box(internet);
        _ = internet.NewClient();
        var theirs = internet.HomeAssociationId;
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("laptop at the table");
        var ours = box.HomeAssociationId;

        // One row of one kind. An entry needs its incident to be taken in; the incident's row is
        // then removed from the file, so the entry alone is what the box holds.
        var incident = Ulids.New();
        var envelope = held switch
        {
            "incident" => Fixtures.Envelope(admin.DeviceId!, [Incident(incident, "Ved bordet", admin.DeviceId!, "2026-12-09T10:00:00Z")], [], []),
            "register" => Fixtures.Envelope(admin.DeviceId!, [], [Contact(Ulids.New(), "Hans", admin.DeviceId!, "2026-12-09T10:00:00Z")], []),
            _ => Fixtures.Envelope(admin.DeviceId!, [Incident(incident, "Ved bordet", admin.DeviceId!, "2026-12-09T10:00:00Z")], [], [Note(admin.DeviceId!, 1, incident, "bord", "2026-12-09T10:01:00Z")]),
        };
        Assert.Empty((await admin.Push(envelope))["rejected"]!.AsArray());
        if (held == "entry")
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = box.Store.Path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM incidents";
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        var counts = box.Store.CountJournal(ours);
        Assert.Equal((held == "entry" ? 1 : 0, held == "incident" ? 1 : 0, held == "register" ? 1 : 0), ((int)counts.Entries, (int)counts.Incidents, (int)counts.Register));

        var preview = await HubClient.Json(await admin.Post("/peers/pair/preview", new JsonObject { ["url"] = InternetUrl }));
        Assert.False(preview["adoptable"]!.GetValue<bool>());
        Assert.Equal(theirs, Fields.String(preview, "theirs"));

        var code = PairingCode(internet);
        var before = Dump(box);
        box.ResetPeerRequests();
        var refused = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        var after = Dump(box);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = await HubClient.Json(refused);
        Assert.Equal(ErrorCodes.AssociationMismatch, Fields.String(body, "code"));
        var details = (JsonObject)body["details"]!;
        Assert.Equal("box_not_empty", Fields.String(details, "reason"));
        Assert.Equal(ours, Fields.String(details, "ours"));
        Assert.Equal(theirs, Fields.String(details, "theirs"));
        Assert.False(details["adoptable"]!.GetValue<bool>());

        // The store is byte for byte what it was, the id too, and nothing but the identity
        // document was asked of the internet hub: the code is unspent.
        output.WriteLine($"{held}: {before.Length} bytes of dump before, {after.Length} after; sha256 {Sha256(before)} before, {Sha256(after)} after; rows entries {Rows(after, "entries")}, incidents {Rows(after, "incidents")}, register {Rows(after, "register")}, devices {Rows(after, "devices")}, audit {Rows(after, "audit")}");
        Assert.True(before == after, "the refused pairing changed the store");
        Assert.NotEmpty(before);
        Assert.Equal(ours, box.HomeAssociationId);
        Assert.Empty(box.Store.FormerAssociationIds());
        Assert.Equal(1, box.PeerRequests);
        Assert.Empty(internet.Store.Peers(theirs));
        var open = Assert.Single(internet.Store.RecentInvitations(internet.Clock.Now), i => i.Role == Roles.Hub);
        Assert.False(open.Used);
        Assert.Equal(0, open.WrongGuesses);
    }

    [Fact]
    public async Task A_fault_inside_the_adoption_leaves_the_old_id_the_store_and_the_code()
    {
        using var internet = InternetHub();
        using var box = Box(internet);
        _ = internet.NewClient();
        var theirs = internet.HomeAssociationId;
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("laptop at the table");
        var staff = box.NewClient();
        await staff.EnrollWithCode(await admin.Invite(), "Anne's iPad");
        var unusedCode = await admin.Invite();
        var ours = box.HomeAssociationId;
        var code = PairingCode(internet);

        // After the last statement, before the commit: everything is re-keyed and then undone.
        var steps = new List<string>();
        box.Adoption.Step = name =>
        {
            steps.Add(name);
            if (name == "audit row")
            {
                throw new IOException("the disk went away");
            }
        };
        var before = Dump(box);
        box.ResetPeerRequests();
        await Assert.ThrowsAsync<IOException>(() => admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code }));
        Assert.Equal(new[] { "devices", "sessions", "peers", "audit", "associations", "events", "invitations", "meta", "audit row" }, steps);
        Assert.True(before == Dump(box), "the failed adoption changed the store");
        Assert.Equal(ours, box.HomeAssociationId);
        Assert.Equal(ours, box.Store.HomeAssociationId(null));
        Assert.Empty(box.Store.FormerAssociationIds());
        Assert.Equal(1, box.PeerRequests);
        Assert.False(Assert.Single(internet.Store.RecentInvitations(internet.Clock.Now), i => i.Role == Roles.Hub).Used);
        // The box is what it was: the admin is logged in under the old id, the open code works.
        Assert.Equal(ours, Fields.String(await HubClient.Json(await admin.Get("/auth/me")), "associationId"));
        var late = box.NewClient();
        await late.EnrollWithCode(unusedCode, "a third device");
        Assert.Equal(ours, late.AssociationId);

        // Without the fault the same code pairs, and the box takes the id.
        box.Adoption.Step = null;
        var paired = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = code });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        Assert.Equal(theirs, box.HomeAssociationId);
    }

    // A code the internet hub refuses after the box has taken the id: the box stays under it,
    // still without a journal, and the next pairing finds the ids equal.
    [Fact]
    public async Task A_refused_code_after_the_adoption_leaves_an_empty_box_under_the_id_it_took()
    {
        using var internet = InternetHub();
        using var box = Box(internet);
        _ = internet.NewClient();
        var theirs = internet.HomeAssociationId;
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword("laptop at the table");

        var wrong = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = "AAAAAAAAAAAAAAAA" });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal(ErrorCodes.BadCode, await HubClient.Code(wrong));
        Assert.Equal(theirs, box.HomeAssociationId);
        Assert.Empty(box.Store.Peers(theirs));

        var paired = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = PairingCode(internet) });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        Assert.False((await HubClient.Json(paired))["associationAdopted"]!.GetValue<bool>());
        Assert.Single(box.Store.AuditPage(theirs, null, 50), r => Fields.String(r, "event") == AuditEvents.AssociationAdopted);
    }

    // The internet hub never re-keys itself, whatever it is asked to pair with.
    [Fact]
    public async Task An_internet_hub_does_not_adopt()
    {
        using var other = InternetHub();
        using var internet = new HubFixture(HubOptions.RoleInternet, name: "hub") { PeerTarget = other };
        _ = other.NewClient();
        var admin = internet.NewClient();
        await admin.EnrollWithAdminPassword();
        var ours = internet.HomeAssociationId;
        var refused = await admin.Post("/peers/pair", new JsonObject { ["url"] = InternetUrl, ["code"] = "AAAAAAAAAAAAAAAA" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ErrorCodes.AssociationMismatch, await HubClient.Code(refused));
        Assert.Equal(ours, internet.HomeAssociationId);
        var preview = await HubClient.Json(await admin.Post("/peers/pair/preview", new JsonObject { ["url"] = InternetUrl }));
        Assert.False(preview["adoptable"]!.GetValue<bool>());
    }
}
