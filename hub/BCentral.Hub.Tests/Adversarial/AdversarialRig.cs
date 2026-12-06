using System.Net;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Merge;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Adversarial;

// The adversarial suite (P4-17, docs/threat-model.md): every control of docs/security.md attacked
// from the outside, against a real hub in process. Written against the running hub and the
// contract, not against the code that built the controls; a test here names its threat-model row.
//
// One hub for the whole collection: two associations seeded on it (A, the home association, and
// B, a second tenant with a staff device of its own), a ledger of every secret a test handed the
// hub, and a sweep of the log sink that every test ends with, so the last test to run checks the
// whole suite's log for every secret the suite ever used. Tests that change hub-wide state (the
// invitation pause, a lockout, a revocation of a shared device) start a hub of their own.
[CollectionDefinition(Name)]
public sealed class AdversarialCollection : ICollectionFixture<AdversarialRig>
{
    public const string Name = "adversarial";
}

public sealed class AdversarialRig : IAsyncLifetime
{
    private readonly List<string> secrets = [];
    private readonly object gate = new();

    public HubFixture Hub { get; } = new();

    // Association A: the hub's home association, its admin device and a staff device.
    public string A => Hub.HomeAssociationId;
    public HubClient AdminA { get; private set; } = null!;
    public HubClient StaffA { get; private set; } = null!;

    // Association B: a second tenant on the same hub, with a staff device enrolled through an
    // invitation row of its own, holding the walkthrough as its journal, a peer row and audit rows.
    public string B { get; } = Ulids.New();
    public HubClient StaffB { get; private set; } = null!;
    public string PeerB { get; private set; } = null!;
    public string InvitationCodeB { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        AdminA = Hub.NewClient();
        await AdminA.EnrollWithAdminPassword("A's admin");
        StaffA = Hub.NewClient();
        await StaffA.EnrollWithCode(await AdminA.Invite(), "A's staff");
        await StaffA.Push(StaffA.OwnWalkthrough());

        Hub.Store.EnsureAssociation(B, Passwords.Hash(HubFixture.StaffPassword, 1000), Passwords.Hash(HubFixture.AdminPassword, 1000), Hub.Clock.Now);
        Hub.Store.CreateInvitation(B, "777777", Roles.Staff, null, null, Hub.Clock.Now, Hub.Clock.Now.AddMinutes(5));
        StaffB = Hub.NewClient();
        var enrolled = await StaffB.EnrollWithCode("777777", "B's laptop");
        Assert.Equal(B, Fields.String(enrolled, "associationId"));
        await StaffB.Push(StaffB.OwnWalkthrough());
        // An open invitation of B's (minted by B's device), a peer row and an audit row of B's.
        InvitationCodeB = await StaffB.Invite();
        var peer = Peers.Peering.NewPeer("https://b-box.box.bcentral.dk", Ulids.New(), "b-box", HubOptions.RoleBox, StaffB.Jwk, Hub.Clock.Now);
        Hub.Store.UpsertPeer(B, peer);
        Hub.Services.GetRequiredService<Peers.PeerDirectory>().Invalidate();
        PeerB = Fields.RequireString(peer, "id");
        Secret(HubFixture.StaffPassword, HubFixture.AdminPassword, "777777", InvitationCodeB, StaffA.Cookie!, StaffB.Cookie!, AdminA.Cookie!);
    }

    public Task DisposeAsync()
    {
        Hub.Dispose();
        return Task.CompletedTask;
    }

    // The ids B's journal has: the walkthrough's, re-minted for B's device.
    public string IdB(string original)
    {
        return StaffB.Id(original);
    }

    // The next deviceSeq a test may use for A's staff device or B's: the walkthrough took 1–13,
    // the tests of the collection run one after the other and share the devices.
    private long seqA = 100;
    private long seqB = 100;

    public long NextSeqA()
    {
        return Interlocked.Increment(ref seqA);
    }

    public long NextSeqB()
    {
        return Interlocked.Increment(ref seqB);
    }

    // Everything a test hands the hub that must never reach the log.
    public void Secret(params string?[] values)
    {
        lock (gate)
        {
            foreach (var value in values)
            {
                if (!string.IsNullOrEmpty(value) && value.Length >= 6)
                {
                    secrets.Add(value);
                }
            }
        }
    }

    // The sweep: no secret of the ledger in any line of the hub's log, at any level.
    public void AssertNoSecretLogged(params string?[] more)
    {
        Secret(more);
        List<string> ledger;
        lock (gate)
        {
            ledger = secrets.ToList();
        }
        AssertNoSecretIn(Hub.Logs, ledger);
    }

    public static void AssertNoSecretIn(LogSink logs, IEnumerable<string> secrets)
    {
        var lines = logs.Lines;
        Assert.NotEmpty(lines);
        foreach (var secret in secrets)
        {
            var hit = lines.FirstOrDefault(line => line.Contains(secret, StringComparison.Ordinal));
            Assert.True(hit is null, $"a secret reached the log: {Redact(secret)} in: {Redact(hit ?? "")}");
        }
    }

    private static string Redact(string text)
    {
        return text.Length <= 8 ? "<redacted>" : text[..4] + "…" + text[^2..];
    }

    // A snapshot of everything the store holds for a tenant, so a test can prove an attack
    // touched no row: the serialised rows, not counts.
    public Snapshot SnapshotOf(string associationId)
    {
        var store = Hub.Store;
        return new Snapshot(
            string.Join("\n", store.AllEntries(associationId).Select(Fields.Serialize)),
            string.Join("\n", store.AllIncidents(associationId).Select(Fields.Serialize)),
            string.Join("\n", store.AllRegisterEntries(associationId).Select(Fields.Serialize)),
            string.Join("\n", store.AllDevices(associationId).Select(d => Fields.Serialize(d.Device))),
            string.Join("\n", store.Peers(associationId).Select(Fields.Serialize)),
            store.AuditPage(associationId, null, 1000).Count,
            store.RecentInvitations(Hub.Clock.Now).Where(i => i.AssociationId == associationId).Select(i => $"{i.Code} {i.Used} {i.Dead} {i.WrongGuesses}").OrderBy(s => s, StringComparer.Ordinal).ToList());
    }

    public sealed record Snapshot(string Entries, string Incidents, string Register, string Devices, string Peers, int AuditRows, IReadOnlyList<string> Invitations)
    {
        // The rows of B that an attack by A must leave as they were. The audit may grow (B's
        // rows are B's own; an attack by A is audited under A), the invitations' guess counters
        // may move (a wrong code counts hub-wide by design, P4-03), so neither is compared here.
        public void AssertRowsUnchanged(Snapshot after)
        {
            Assert.Equal(Entries, after.Entries);
            Assert.Equal(Incidents, after.Incidents);
            Assert.Equal(Register, after.Register);
            Assert.Equal(Devices, after.Devices);
            Assert.Equal(Peers, after.Peers);
        }
    }

    // A note of `deviceId` with the next number, unsigned (the caller signs).
    public static JsonObject Note(string deviceId, long seq, string incidentId, string text, string? at = null)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["deviceId"] = deviceId,
            ["deviceSeq"] = seq,
            ["incidentId"] = incidentId,
            ["timestamp"] = at ?? "2026-10-28T19:50:00Z",
            ["clockTrust"] = ClockTrusts.Manual,
            ["operator"] = "Anne",
            ["type"] = EntryTypes.Note,
            ["text"] = text,
        };
    }

    // The rejected list of a push answer as id → reason.
    public static Dictionary<string, string> Rejected(JsonObject result)
    {
        return result["rejected"]!.AsArray().Select(r => (JsonObject)r!).ToDictionary(r => Fields.RequireString(r, "id"), r => Fields.RequireString(r, "reason"), StringComparer.Ordinal);
    }

    // The push answer names `id` among the rejected with `reason`; the whole answer on failure.
    public static void AssertRejected(JsonObject result, string id, string reason)
    {
        var rejected = Rejected(result);
        Assert.True(rejected.TryGetValue(id, out var actual), $"{id} was not rejected: {Fields.Serialize(result)}");
        Assert.True(actual == reason, $"{id} was rejected as {actual}, not {reason}: {Fields.Serialize(result)}");
    }

    // The status with the body in the message when it is not the expected one.
    public static async Task AssertStatus(HttpStatusCode expected, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.PathAndQuery} answered {(int)response.StatusCode}, not {(int)expected}: {body}");
    }

    // A staff device of A's of its own (its own address, its own lockout counters), enrolled by
    // A's admin; its cookie and code go to the ledger.
    public async Task<HubClient> NewStaff(string name)
    {
        var code = await AdminA.Invite();
        var client = Hub.NewClient();
        await client.EnrollWithCode(code, name);
        Secret(code, client.Cookie);
        return client;
    }

    // The hub is healthy: /healthz answers 200 {"ok":true}.
    public static async Task AssertHealthy(HubClient client)
    {
        var response = await client.Get("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await HubClient.Json(response))["ok"]!.GetValue<bool>());
    }

    // Every operation of the contract as "METHOD /path", with the path's parameters as named.
    public IReadOnlyList<(string Method, string Path)> ContractOperations()
    {
        var index = Hub.Services.GetRequiredService<Contract.OpenApiContract>().Index();
        return index.Select(pair => (pair.Key.Split(' ')[0], pair.Key.Split(' ')[1])).ToList();
    }

    // A reject reason an entry of B gets from A's session, whichever the hub chose: the entry
    // names B's device or B's incident, both unknown to A's tenant.
    public static readonly string[] ForeignReasons = [RejectReasons.UnknownDevice, RejectReasons.UnknownIncident, RejectReasons.NotYourDevice, RejectReasons.BadSignature];
}
