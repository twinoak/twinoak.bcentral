using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Tests.Http;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// docs/threat-model.md, "Logs": a sink over the hub's log at every level; after the whole suite
// (every test of the collection ends with the sweep over the ledger of every secret it used) no
// password, code, nonce, cookie, signature, key or entry text is in it. This class is the sweep's
// own scenario: one of each kind of secret handed to the hub on purpose.
[Collection(AdversarialCollection.Name)]
public sealed class LogTests
{
    private readonly AdversarialRig rig;

    public LogTests(AdversarialRig rig)
    {
        this.rig = rig;
    }

    [Fact]
    public async Task No_password_code_nonce_cookie_signature_key_or_entry_text_is_in_the_log()
    {
        // A code, minted and used; a wrong code; the admin password at a bootstrap and a wrong one.
        var code = await rig.AdminA.Invite();
        var staff = rig.Hub.NewClient();
        await staff.EnrollWithCode(code, "logs this");
        var cookie = staff.Cookie!.Split('=')[1];
        var wrongCode = "123456";
        await rig.Hub.NewClient().Post("/auth/enroll", new JsonObject { ["code"] = wrongCode, ["deviceName"] = "x", ["publicKey"] = rig.Hub.NewClient().Jwk });
        var wrongPassword = "not-the-admin-password-at-all";
        await rig.Hub.NewClient().Post("/auth/enroll", new JsonObject { ["adminPassword"] = wrongPassword, ["deviceName"] = "x", ["publicKey"] = rig.Hub.NewClient().Jwk });
        // A login with the staff password (first contact after the sessions are gone), a nonce and
        // a login signature.
        rig.Hub.Store.DeleteSessionsForDevice(rig.A, staff.DeviceId!);
        staff.Cookie = null;
        var nonce = await staff.Challenge();
        var time = rig.Hub.Clock.Now.ToUnixTimeSeconds();
        var loginSignature = DeviceKeys.Sign(staff.Key, DeviceKeys.LoginMessage(nonce, rig.Hub.Origin, time));
        var login = await staff.Post("/auth/login", new JsonObject { ["deviceId"] = staff.DeviceId, ["unixTime"] = time, ["nonce"] = nonce, ["signature"] = loginSignature, ["password"] = HubFixture.StaffPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie2 = staff.Cookie!.Split('=')[1];
        var wrongStaffPassword = "wrong-staff-password-77";
        rig.Hub.Store.DeleteSessionsForDevice(rig.A, staff.DeviceId!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.Login(wrongStaffPassword)).StatusCode);
        await staff.LoginOrThrow(HubFixture.StaffPassword);
        // An entry with a text and a signature, accepted; one refused for its signature. The
        // device's journal first (the walkthrough as its own), so it has an incident to write into.
        await staff.Push(staff.OwnWalkthrough());
        var text = "Ringede til Hans: kælderen er tør, pumpen slukket kl. 21:14";
        var note = AdversarialRig.Note(staff.DeviceId!, 50, staff.Id(Fixtures.Incident), text);
        note["signature"] = staff.Sign(note);
        var entrySignature = Fields.RequireString(note, "signature");
        Assert.Equal(1, (await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [note])))["accepted"]!.GetValue<long>());
        var forged = AdversarialRig.Note(staff.DeviceId!, 51, staff.Id(Fixtures.Incident), "a text the hub refused");
        forged["signature"] = rig.AdminA.Sign(forged);
        await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [forged]));
        // The keys: the device's private key in two spellings, the hub's own.
        var privateKey = Convert.ToBase64String(staff.Key.ExportPkcs8PrivateKey());
        var d = Base64Url.Encode(staff.Key.ExportParameters(true).D!);
        var hubKey = Convert.ToBase64String(rig.Hub.Store.HubKey().Pkcs8PrivateKey);
        using var hubEcdsa = DeviceKeys.FromPkcs8(rig.Hub.Store.HubKey().Pkcs8PrivateKey);
        var hubD = Base64Url.Encode(hubEcdsa.ExportParameters(true).D!);
        // The public key's coordinates are not secret, but they are a device's identity: not in
        // the log either.
        var x = Fields.RequireString(staff.Jwk, "x");

        var lines = rig.Hub.Logs.Lines;
        Assert.Contains(lines, line => line.Contains("bcentral hub", StringComparison.Ordinal));
        rig.AssertNoSecretLogged(code, wrongCode, wrongPassword, HubFixture.StaffPassword, HubFixture.AdminPassword, wrongStaffPassword, nonce, cookie, cookie2, loginSignature, text, "a text the hub refused", entrySignature, Fields.String(forged, "signature"), privateKey, d, hubKey, hubD, x);

        // The audit rows carry reasons and ids, never a secret.
        var audit = await HubClient.Json(await rig.AdminA.Get("/admin/audit?limit=1000"));
        var auditText = Fields.Serialize(audit);
        foreach (var secret in new[] { code, wrongCode, wrongPassword, HubFixture.StaffPassword, HubFixture.AdminPassword, wrongStaffPassword, nonce, cookie, cookie2, loginSignature, text, entrySignature, privateKey, d, hubKey })
        {
            Assert.DoesNotContain(secret, auditText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_refused_request_s_body_is_not_in_the_log()
    {
        var staff = rig.StaffA;
        const string marker = "P4-17-MARKER-REFUSED-BODY";
        // Refused by the schema, by the ownership rule, by the role and by the CSRF rule.
        await staff.Post("/sync/entries", new JsonObject { ["format"] = marker });
        var note = AdversarialRig.Note(rig.AdminA.DeviceId!, 777, staff.Id(Fixtures.Incident), marker);
        note["signature"] = staff.Sign(note);
        await staff.Push(Fixtures.Envelope(staff.DeviceId!, [], [], [note]));
        await staff.Post("/admin/password", new JsonObject { ["role"] = Roles.Staff, ["newPassword"] = marker + "-password" });
        await staff.Send(HttpMethod.Post, "/auth/invitations", new JsonObject { ["x"] = marker }, request => request.Headers.Remove("X-BCentral-Request"));
        await staff.Post("/auth/login", new JsonObject { ["deviceId"] = staff.DeviceId, ["unixTime"] = 1, ["nonce"] = marker, ["signature"] = marker });
        Assert.DoesNotContain(rig.Hub.Logs.Lines, line => line.Contains(marker, StringComparison.Ordinal));
        rig.AssertNoSecretLogged(marker + "-password");
    }
}
