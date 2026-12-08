using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using BCentral.Hub.Peers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The CLI's commands: hash-password, box add, box revoke, box list.
public sealed class CliTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void Hash_password_reads_stdin_and_prints_a_hash_that_verifies()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["hash-password"], stdout, stderr, new StringReader("korrekt-hest-batteri-7\n"));
        Assert.Equal(0, code);
        var hash = stdout.ToString().Trim();
        Assert.StartsWith("pbkdf2-sha256$600000$", hash, StringComparison.Ordinal);
        Assert.True(Passwords.Verify("korrekt-hest-batteri-7", hash));

        var tooShort = Cli.Run(["--hash-password", "short"], new StringWriter(), stderr, new StringReader(""));
        Assert.Equal(1, tooShort);
    }

    [Fact]
    public void Box_add_prints_a_pairing_code_for_the_home_association()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["box", "add", "gvf", "--data", temp.Directory, "--contract", Fixtures.ContractDirectory], stdout, stderr, new StringReader(""));
        Assert.Equal(0, code);
        var pairing = stdout.ToString().Trim();
        Assert.Matches("^[A-Z2-7]{16}$", pairing);
        Assert.Contains("box 'gvf'", stderr.ToString(), StringComparison.Ordinal);
        var row = Assert.Single(temp.Store.RecentInvitations(DateTimeOffset.UtcNow));
        Assert.Equal(Roles.Hub, row.Role);
        Assert.Equal("gvf", row.Name);
        Assert.Equal(pairing, row.Code);

        var badName = Cli.Run(["box", "add", "Not Valid", "--data", temp.Directory], new StringWriter(), new StringWriter(), new StringReader(""));
        Assert.Equal(1, badName);

        var listed = new StringWriter();
        Assert.Equal(0, Cli.Run(["box", "list", "--data", temp.Directory, "--contract", Fixtures.ContractDirectory], listed, stderr, new StringReader("")));
        Assert.Contains("pending  gvf", listed.ToString(), StringComparison.Ordinal);
        Assert.Contains("no box is paired", listed.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, Cli.Run(["box"], new StringWriter(), new StringWriter(), new StringReader("")));
        Assert.Equal(2, Cli.Run(["box", "frobnicate", "gvf"], new StringWriter(), new StringWriter(), new StringReader("")));
    }

    // `bcentral box revoke <short>` on the internet hub: the lost box's hub device is revoked as
    // DELETE /admin/devices/{id} would do it, its peer row is gone, and the box can no longer log in.
    [Fact]
    public async Task Box_revoke_revokes_the_paired_box_and_box_list_shows_it()
    {
        var association = Ulids.New();
        using var internet = new HubFixture(HubOptions.RoleInternet, associationId: association, name: "hub", extra: new Dictionary<string, string> { ["BCENTRAL_PUBLIC_URL"] = "https://hub.bcentral.dk" });
        using var box = new HubFixture(HubOptions.RoleBox, associationId: association, name: "gvf") { PeerTarget = internet };
        _ = internet.NewClient();
        var (code, _) = internet.Services.GetRequiredService<Invitations>().MintPairing(association, "gvf");
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        var paired = await admin.Post("/peers/pair", new JsonObject { ["url"] = "https://hub.bcentral.dk", ["code"] = code });
        Assert.Equal(HttpStatusCode.Created, paired.StatusCode);
        var peer = await HubClient.Json(paired);
        var loginDevice = box.Store.GetMeta(Peering.LoginDeviceKey(Fields.RequireString(peer, "id")))!;

        var asBox = internet.NewClient();
        asBox.Key.ImportParameters(DeviceKeys.FromPkcs8(box.Store.HubKey().Pkcs8PrivateKey).ExportParameters(true));
        asBox.DeviceId = loginDevice;
        await asBox.LoginOrThrow();
        Assert.Equal(HttpStatusCode.OK, (await asBox.Get("/sync/summary")).StatusCode);

        var listed = new StringWriter();
        Assert.Equal(0, Cli.Run(["box", "list", "--data", internet.DataDirectory, "--contract", Fixtures.ContractDirectory], listed, new StringWriter(), new StringReader("")));
        Assert.Contains($"box      gvf              {loginDevice}", listed.ToString(), StringComparison.Ordinal);
        Assert.Contains("active", listed.ToString(), StringComparison.Ordinal);

        var unknown = Cli.Run(["box", "revoke", "nosuchbox", "--data", internet.DataDirectory, "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader(""));
        Assert.Equal(1, unknown);

        var stdout = new StringWriter();
        var revoked = Cli.Run(["box", "revoke", "gvf", "--data", internet.DataDirectory, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader(""));
        Assert.Equal(0, revoked);
        Assert.Contains(loginDevice, stdout.ToString(), StringComparison.Ordinal);

        // The running hub sees it: the box's session answers device_revoked, its login is refused,
        // the peer row and the CORS allowance are gone.
        var next = await asBox.Get("/sync/summary");
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(next));
        var login = await asBox.Login();
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal(ErrorCodes.DeviceRevoked, await HubClient.Code(login));
        var internetAdmin = internet.NewClient();
        await internetAdmin.EnrollWithAdminPassword("internet admin");
        Assert.Empty(await HubClient.JsonArray(await internetAdmin.Get("/peers")));
        var device = (await HubClient.JsonArray(await internetAdmin.Get("/admin/devices"))).Select(d => (JsonObject)d!).Single(d => Fields.String(d, "deviceId") == loginDevice);
        Assert.True(device["revoked"]!.GetValue<bool>());
        internet.Services.GetRequiredService<PeerDirectory>().Invalidate();
        Assert.False(internet.Services.GetRequiredService<PeerDirectory>().IsAllowedOrigin("https://gvf.box.bcentral.dk"));
        var audit = await HubClient.Json(await internetAdmin.Get("/admin/audit?limit=50"));
        Assert.Contains(audit["rows"]!.AsArray(), r => Fields.String((JsonObject)r!, "event") == AuditEvents.DeviceRevoked && Fields.String((JsonObject)r!, "deviceId") == loginDevice);

        listed = new StringWriter();
        Assert.Equal(0, Cli.Run(["box", "list", "--data", internet.DataDirectory, "--contract", Fixtures.ContractDirectory], listed, new StringWriter(), new StringReader("")));
        Assert.Contains($"revoked  gvf              {loginDevice}", listed.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("active", listed.ToString(), StringComparison.Ordinal);
    }

    // `bcentral verify <export.json>` (P4-16): the walkthrough as a device's own journal, pushed
    // to a hub, exported with the devices the hub lists, passes; one changed byte fails it; the
    // hub's store supplies a key the export lacks; `verify --store` checks the hub's own journal.
    [Fact]
    public async Task Verify_passes_a_signed_export_and_catches_one_changed_byte()
    {
        using var hub = new HubFixture(HubOptions.RoleInternet, name: "hub");
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword("Thomas' laptop");
        await client.Push(client.OwnWalkthrough());
        var devices = (await HubClient.Json(await client.Get("/sync/devices")))["devices"]!.AsArray().Select(d => (JsonObject)d!).ToList();

        // The export as the app writes it: the envelope with the devices in the export's shape.
        var export = client.OwnWalkthrough();
        export["devices"] = new JsonArray(devices.Select(d => (JsonNode)new JsonObject
        {
            ["deviceId"] = Fields.RequireString(d, "deviceId"),
            ["name"] = Fields.RequireString(d, "name"),
            ["role"] = Fields.RequireString(d, "role"),
            ["publicKey"] = d["publicKey"]!.DeepClone(),
            ["revoked"] = Devices.IsRevoked(d),
        }).ToArray());
        var file = Path.Combine(temp.Directory, "export.json");
        File.WriteAllText(file, Fields.Serialize(export));

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["verify", file, "--contract", Fixtures.ContractDirectory], stdout, stderr, new StringReader(""));
        Assert.Equal(0, code);
        Assert.Contains("ok      13 entries", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("Thomas' laptop (admin, known): 13 entries, 13 verified", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("2 device keys", stderr.ToString(), StringComparison.Ordinal);

        // One byte changed in one entry's text: that entry fails and the exit code says so.
        var text = File.ReadAllText(file);
        var target = "Ringede til forsyningen";
        Assert.Contains(target, text, StringComparison.Ordinal);
        File.WriteAllText(file, text.Replace(target, "Ringede til forsyningem", StringComparison.Ordinal));
        stdout = new StringWriter();
        Assert.Equal(1, Cli.Run(["verify", file, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader("")));
        Assert.Contains("FAIL    " + client.Id(Fixtures.W.Note), stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("bad_signature", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("FAILED  13 entries: 1 bad signature(s)", stdout.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("forsyningem", stdout.ToString(), StringComparison.Ordinal);

        // From stdin, without the devices: nobody is known — unless the hub's store is asked.
        export.Remove("devices");
        stdout = new StringWriter();
        Assert.Equal(1, Cli.Run(["verify", "-", "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader(Fields.Serialize(export))));
        Assert.Contains("1 from unknown device(s)", stdout.ToString(), StringComparison.Ordinal);
        stdout = new StringWriter();
        Assert.Equal(0, Cli.Run(["verify", "-", "--data", hub.DataDirectory, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader(Fields.Serialize(export))));
        Assert.Contains("ok      13 entries", stdout.ToString(), StringComparison.Ordinal);

        // The hub's own journal: the nine entries the push took (the radio facts were hub_only).
        stdout = new StringWriter();
        stderr = new StringWriter();
        Assert.Equal(0, Cli.Run(["verify", "--store", "--data", hub.DataDirectory, "--contract", Fixtures.ContractDirectory], stdout, stderr, new StringReader("")));
        Assert.Contains("ok      9 entries", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("9 entries", stderr.ToString(), StringComparison.Ordinal);

        // Not an export, not JSON, no file: 1 with a reason; no target: 2.
        Assert.Equal(1, Cli.Run(["verify", "-", "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader("{\"format\":\"x\"}")));
        Assert.Equal(1, Cli.Run(["verify", "-", "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader("not json")));
        Assert.Equal(1, Cli.Run(["verify", Path.Combine(temp.Directory, "missing.json"), "--contract", Fixtures.ContractDirectory], new StringWriter(), new StringWriter(), new StringReader("")));
        Assert.Equal(2, Cli.Run(["verify"], new StringWriter(), new StringWriter(), new StringReader("")));
    }

    // `bcentral signatures on|off` (P5-10): the association's requireSignatures flag from the
    // command line, obeyed by the running hub on the next push, stamped so it travels, audited.
    [Fact]
    public async Task Signatures_off_lets_an_unsigned_entry_in_and_on_refuses_it_again()
    {
        using var hub = new HubFixture(HubOptions.RoleInternet, name: "hub");
        var client = hub.NewClient();
        await client.EnrollWithAdminPassword("Thomas' laptop");
        var envelope = client.OwnWalkthrough();
        var unsigned = (JsonObject)envelope["entries"]!.AsArray().First(e => Fields.String((JsonObject)e!, "id") == client.Id(Fixtures.W.Note))!;
        unsigned.Remove("signature");
        var refused = await HubClient.Json(await client.Post("/sync/entries", envelope));
        Assert.Contains(refused["rejected"]!.AsArray(), r => Fields.String((JsonObject)r!, "id") == client.Id(Fixtures.W.Note) && Fields.String((JsonObject)r!, "reason") == "signature_required");
        var before = hub.Store.Association(hub.HomeAssociationId)!;
        Assert.True(before.RequireSignatures);

        var stdout = new StringWriter();
        Assert.Equal(0, Cli.Run(["signatures", "off", "--data", hub.DataDirectory, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader("")));
        Assert.StartsWith("signatures off: association " + hub.HomeAssociationId, stdout.ToString(), StringComparison.Ordinal);
        var off = hub.Store.Association(hub.HomeAssociationId)!;
        Assert.False(off.RequireSignatures);
        // Stamped: the version is newer than the one the peers hold, so it reaches them.
        Assert.True(string.CompareOrdinal(off.UpdatedAt, before.UpdatedAt) > 0);
        Assert.Equal(before.StaffPasswordHash, off.StaffPasswordHash);
        var taken = await HubClient.Json(await client.Post("/sync/entries", envelope));
        Assert.DoesNotContain(taken["rejected"]!.AsArray(), r => Fields.String((JsonObject)r!, "id") == client.Id(Fixtures.W.Note));
        Assert.NotNull(hub.Store.Entry(hub.HomeAssociationId, client.Id(Fixtures.W.Note)));

        stdout = new StringWriter();
        Assert.Equal(0, Cli.Run(["signatures", "on", "--data", hub.DataDirectory, "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader("")));
        Assert.StartsWith("signatures on: association " + hub.HomeAssociationId, stdout.ToString(), StringComparison.Ordinal);
        Assert.True(hub.Store.Association(hub.HomeAssociationId)!.RequireSignatures);
        var audit = (await HubClient.Json(await client.Get("/admin/audit?limit=50")))["rows"]!.AsArray().Select(r => (JsonObject)r!).ToList();
        Assert.Contains(audit, r => Fields.String(r, "event") == AuditEvents.SignaturesChanged && Fields.String(r, "detail") == "off by cli");
        Assert.Contains(audit, r => Fields.String(r, "event") == AuditEvents.SignaturesChanged && Fields.String(r, "detail") == "on by cli");

        // Usage: the word must be on or off; a store that never served has no association row.
        Assert.Equal(2, Cli.Run(["signatures"], new StringWriter(), new StringWriter(), new StringReader("")));
        Assert.Equal(2, Cli.Run(["signatures", "maybe", "--data", hub.DataDirectory], new StringWriter(), new StringWriter(), new StringReader("")));
        var stderr = new StringWriter();
        Assert.Equal(1, Cli.Run(["signatures", "off", "--data", temp.Directory, "--contract", Fixtures.ContractDirectory], new StringWriter(), stderr, new StringReader("")));
        Assert.Contains("start the hub once", stderr.ToString(), StringComparison.Ordinal);
    }

    // `bcentral verify` on the app's export of a drill (P5-10; P4-16's follow-up): the devices'
    // entries in other incidents are not in the file, so the report says "scoped export" beside
    // the gaps; an export with a real incident in it does not.
    [Fact]
    public void Verify_says_scoped_export_when_every_incident_in_the_file_is_a_drill()
    {
        var fixture = SignatureTests.SignedFixture();
        using var key = Signing.FromPrivateJwk((JsonObject)fixture["privateKey"]!);
        var export = SignatureTests.SignedWalkthrough(key);
        export["devices"] = new JsonArray(SignatureTests.WalkthroughDevice((JsonObject)fixture["publicKey"]!));

        var stdout = new StringWriter();
        Assert.Equal(0, Cli.Run(["verify", "-", "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader(Fields.Serialize(export))));
        Assert.DoesNotContain("scoped export", stdout.ToString(), StringComparison.Ordinal);

        // The same journal as a drill, with the first four entries left out (they belong to
        // another incident of the same device): the gap is there, and so is the line.
        var drill = Fields.Clone(export);
        ((JsonObject)drill["incidents"]![0]!)["drill"] = true;
        var entries = drill["entries"]!.AsArray();
        for (var i = 0; i < 4; i++)
        {
            entries.RemoveAt(0);
        }
        stdout = new StringWriter();
        Assert.Equal(0, Cli.Run(["verify", "-", "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader(Fields.Serialize(drill))));
        var lines = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToList();
        Assert.Contains(lines, line => line.StartsWith("gap     device " + Fixtures.Device + ": deviceSeq 0 is followed by 5", StringComparison.Ordinal));
        Assert.StartsWith("scoped  scoped export: every incident in this file is a drill", lines[^2], StringComparison.Ordinal);
        Assert.StartsWith("ok      9 entries", lines[^1], StringComparison.Ordinal);

        // No incident in the file says nothing about its scope.
        var bare = Fields.Clone(drill);
        bare["incidents"] = new JsonArray();
        stdout = new StringWriter();
        Cli.Run(["verify", "-", "--contract", Fixtures.ContractDirectory], stdout, new StringWriter(), new StringReader(Fields.Serialize(bare)));
        Assert.DoesNotContain("scoped export", stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Help_and_unknown_commands()
    {
        var stdout = new StringWriter();
        Assert.Equal(0, Cli.Run(["--help"], stdout, new StringWriter(), new StringReader("")));
        Assert.Contains("hash-password", stdout.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, Cli.Run(["frobnicate"], new StringWriter(), new StringWriter(), new StringReader("")));
    }
}
