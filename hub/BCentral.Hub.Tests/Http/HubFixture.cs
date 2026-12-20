using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace BCentral.Hub.Tests.Http;

// One hub in process: its own data directory, a small app build, the passwords below (hashed at a
// low PBKDF2 cost so a test suite can log in often), every log line captured, every response
// checked against the contract (BCENTRAL_CHECK_RESPONSES=1), and a clock the tests can move.
public sealed class HubFixture : WebApplicationFactory<Program>
{
    public const string StaffPassword = "staff-kaffe-lygte-9";
    public const string AdminPassword = "admin-regn-kort-4";
    public const string SetupPassword = "setup-korrekt-hest-7";
    public const string PublicUrl = "https://localhost";

    private readonly Dictionary<string, string> settings;

    // The class fixture: an internet hub in operational mode.
    public HubFixture()
        : this(HubOptions.RoleInternet)
    {
    }

    // xunit allows one public constructor on a class fixture; the tests that need a box, setup
    // mode or a tenant of their own use this one.
    // `extra` adds or overrides settings (the radio tests point BCENTRAL_RADIO at a fake companion).
    internal HubFixture(string role, string mode = HubOptions.ModeOperational, string? associationId = null, string? name = null, string? appDirectory = null, IReadOnlyDictionary<string, string>? extra = null, string? dataDirectory = null)
    {
        // `dataDirectory`: a data directory that holds a store already (P5-12: a spare box whose
        // /data was restored from a backup); the fixture owns it from here on.
        DataDirectory = dataDirectory ?? Path.Combine(Path.GetTempPath(), "bcentral-http-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
        AppDirectory = appDirectory ?? FixtureApp();
        settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BCENTRAL_DATA"] = DataDirectory,
            ["BCENTRAL_APP"] = AppDirectory,
            ["BCENTRAL_CONTRACT"] = Fixtures.ContractDirectory,
            ["BCENTRAL_PUBLIC_URL"] = PublicUrl,
            ["BCENTRAL_ROLE"] = role,
            ["BCENTRAL_MODE"] = mode,
            ["BCENTRAL_NAME"] = name ?? (role == HubOptions.RoleBox ? "gvf" : "hub"),
            ["BCENTRAL_STAFF_PASSWORD_HASH"] = Passwords.Hash(StaffPassword, 1000),
            ["BCENTRAL_ADMIN_PASSWORD_HASH"] = Passwords.Hash(AdminPassword, 1000),
            ["BCENTRAL_SETUP_PASSWORD_HASH"] = Passwords.Hash(SetupPassword, 1000),
            ["BCENTRAL_CHECK_RESPONSES"] = "1",
        };
        if (associationId is not null)
        {
            settings["BCENTRAL_ASSOCIATION_ID"] = associationId;
        }
        foreach (var pair in extra ?? new Dictionary<string, string>())
        {
            settings[pair.Key] = pair.Value;
        }
        ClientOptions.BaseAddress = new Uri(PublicUrl);
        ClientOptions.HandleCookies = false;
        ClientOptions.AllowAutoRedirect = false;
    }

    public string DataDirectory { get; }
    public string AppDirectory { get; }
    // The origin this hub's devices sign at login (BCENTRAL_PUBLIC_URL; a test may override it).
    public string Origin => settings["BCENTRAL_PUBLIC_URL"];
    public TestClock Clock { get; } = new();
    public LogSink Logs { get; } = new();
    // The same records as the hub's console writes them (P5-38): through the formatter its
    // console options name, line by line.
    public ConsoleSink ConsoleLog { get; } = new();
    // Another hub whose TestServer answers this hub's outgoing peer calls (pairing, the round).
    public HubFixture? PeerTarget { get; set; }
    // What the host says about its clock (the internet hub's clockTrust, P5-04): true, false, or
    // null for a host that cannot say. May change while the hub runs.
    public Func<bool?>? HostSynchronised { get; set; }
    // Every outgoing peer call counted (the "no call while the uplink is down" rule), a hook
    // that may hold a call (a round under way), and a fault that fails one (a round interrupted).
    public int PeerRequests => Volatile.Read(ref peerRequests);
    public Func<HttpRequestMessage, Task>? PeerHook { get; set; }
    public Func<HttpRequestMessage, Exception?>? PeerFault { get; set; }
    private int peerRequests;
    // A fault inside the adoption's transaction (P5-15): Step is told each step's name.
    public AdoptionSteps Adoption { get; } = new();

    public void ResetPeerRequests()
    {
        Volatile.Write(ref peerRequests, 0);
    }

    public SqliteStore Store => Services.GetRequiredService<SqliteStore>();
    public string HomeAssociationId => Services.GetRequiredService<HomeAssociation>().AssociationId;
    public string HubId => Services.GetRequiredService<HubIdentityInfo>().HubId;

    // The hub is built the way `bcentral serve` builds it, with the test's settings, a TestServer
    // and the log sink added through HubHost's hook; the factory then owns the started host.
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var app = HubHost.Build([], b =>
        {
            b.Configuration.AddInMemoryCollection(settings!);
            b.WebHost.UseTestServer();
            b.Logging.ClearProviders();
            b.Logging.SetMinimumLevel(LogLevel.Trace);
            b.Logging.AddProvider(Logs);
            // Built with the host's services: the formatter is the one the console logger would
            // pick, by the name in the hub's ConsoleLoggerOptions.
            b.Services.AddSingleton<ILoggerProvider>(services =>
            {
                var name = services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName;
                ConsoleLog.Attach(services.GetServices<ConsoleFormatter>().Single(formatter => formatter.Name == name));
                return ConsoleLog;
            });
            b.Services.AddTransient<IStartupFilter, FakeRemoteIp>();
            // The host's NTP state as the test says it (P5-04); by default this host cannot say,
            // whatever the machine the tests run on, so no test depends on its kernel.
            b.Services.AddSingleton(new HostSyncProbe(() => HostSynchronised?.Invoke()));
            b.Services.AddSingleton(Adoption);
            if (PeerTarget is not null)
            {
                var target = PeerTarget;
                b.Services.AddHttpClient(Peers.PeerRoutes.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => target.Server.CreateHandler())
                    .AddHttpMessageHandler(() => new PeerHandler(this));
            }
        }, Clock);
        app.Start();
        return app;
    }

    public HubClient NewClient()
    {
        return new HubClient(this, CreateClient());
    }

    // A build stand-in: an entry page and one hashed asset. The real build is used where present
    // (AppTests).
    private static string FixtureApp()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bcentral-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        File.WriteAllText(Path.Combine(directory, "index.html"), "<!doctype html>\n<html lang=\"da\">\n  <head>\n    <meta charset=\"UTF-8\" />\n    <script type=\"module\" src=\"/assets/index-abc123.js\"></script>\n  </head>\n  <body><div id=\"app\"></div></body>\n</html>\n");
        File.WriteAllText(Path.Combine(directory, "assets", "index-abc123.js"), "console.log('bcentral');\n");
        File.WriteAllText(Path.Combine(directory, "sw.js"), "// service worker\n");
        File.WriteAllText(Path.Combine(directory, "manifest.webmanifest"), "{\"name\":\"BCentral\"}\n");
        File.WriteAllText(Path.Combine(directory, "version.txt"), "0.4.0-test\n");
        return directory;
    }

    // Writes the agent's status.json of a box fixture with the uplink up or down (the peer sync
    // scheduler and the presence window read it).
    public void SetUplink(bool up)
    {
        var status = new JsonObject
        {
            ["mode"] = HubOptions.ModeOperational,
            ["at"] = Timestamps.Wire(Clock.Now),
            ["presence"] = new JsonObject { ["open"] = false, ["until"] = null },
            ["uplink"] = new JsonObject { ["kind"] = "ethernet", ["up"] = up, ["interface"] = "eth0", ["at"] = Timestamps.Wire(Clock.Now) },
        };
        var path = Path.Combine(DataDirectory, "status.json");
        File.WriteAllText(path + ".tmp", Fields.Serialize(status));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    // Sits between this hub's peer client and the target's TestServer.
    private sealed class PeerHandler : DelegatingHandler
    {
        private readonly HubFixture hub;

        public PeerHandler(HubFixture hub)
        {
            this.hub = hub;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref hub.peerRequests);
            if (hub.PeerHook is { } hook)
            {
                await hook(request);
            }
            if (hub.PeerFault?.Invoke(request) is { } fault)
            {
                throw fault;
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }
        SqliteConnection.ClearAllPools();
        foreach (var directory in new[] { DataDirectory, AppDirectory })
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A pooled handle may still be closing on Windows.
            }
            catch (UnauthorizedAccessException)
            {
                // The same, under another name.
            }
        }
    }
}

// The tests only ever move the clock forward (a window that saw a later time must not see an
// earlier one afterwards, exactly as on a real hub). It is the hub's one TimeProvider (P5-04):
// the routes, the radio and the peer rounds of a fixture all step with it.
public sealed class TestClock : TimeProvider
{
    private TimeSpan offset;

    public TimeSpan Offset
    {
        get => offset;
        set => offset = value < offset ? throw new ArgumentOutOfRangeException(nameof(value), "the test clock only moves forward") : value;
    }

    public DateTimeOffset Now => GetUtcNow();

    public override DateTimeOffset GetUtcNow()
    {
        return DateTimeOffset.UtcNow + offset;
    }
}

// The TestServer has no remote address; every client gets its own from the X-Test-Ip header, so
// the per-IP limits see the devices of a test as different machines (as the box's wifi does).
public sealed class FakeRemoteIp : IStartupFilter
{
    public const string Header = "X-Test-Ip";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, following) =>
            {
                if (context.Request.Headers.TryGetValue(Header, out var ip) && IPAddress.TryParse(ip.ToString(), out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }
                await following(context);
            });
            next(app);
        };
    }
}

// Every log line of the hub at every level, for the no-secrets test.
public sealed class LogSink : ILoggerProvider
{
    private readonly List<string> lines = [];
    private readonly object gate = new();

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (gate)
            {
                return lines.ToList();
            }
        }
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new Logger(this, categoryName);
    }

    public void Dispose()
    {
    }

    private void Add(string line)
    {
        lock (gate)
        {
            lines.Add(line);
        }
    }

    private sealed class Logger : ILogger
    {
        private readonly LogSink sink;
        private readonly string category;

        public Logger(LogSink sink, string category)
        {
            this.sink = sink;
            this.category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            sink.Add("scope " + state);
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            sink.Add($"{logLevel} {category}: {formatter(state, exception)} {exception}");
        }
    }
}

// The hub's console output (P5-38), without a console: every record goes through the hub's own
// console formatter into a text, exactly as Microsoft's ConsoleLogger hands it one (a LogEntry, the
// scopes, a writer), and the tests read that text as lines. A record's first line begins with its
// time; a line that begins with white space continues the record above it.
public sealed class ConsoleSink : ILoggerProvider, ISupportExternalScope
{
    public const string RecordStart = @"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z (trce|dbug|info|warn|fail|crit) [^ ]+: ";

    private readonly StringBuilder text = new();
    private readonly object gate = new();
    private ConsoleFormatter? formatter;
    private IExternalScopeProvider? scopes;

    public void Attach(ConsoleFormatter consoleFormatter)
    {
        formatter = consoleFormatter;
    }

    public string FormatterName => formatter?.Name ?? "";

    // Everything written so far, as a reader of the console sees it: split at line feeds.
    public IReadOnlyList<string> Lines
    {
        get
        {
            string all;
            lock (gate)
            {
                all = text.ToString();
            }
            var lines = all.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
            if (lines.Count > 0 && lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }
            return lines;
        }
    }

    // The lines that start a record.
    public IReadOnlyList<string> Records => Lines.Where(line => line.Length > 0 && !char.IsWhiteSpace(line[0])).ToList();

    public ILogger CreateLogger(string categoryName)
    {
        return new Logger(this, categoryName);
    }

    public void SetScopeProvider(IExternalScopeProvider scopeProvider)
    {
        scopes = scopeProvider;
    }

    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        private readonly ConsoleSink sink;
        private readonly string category;

        public Logger(ConsoleSink sink, string category)
        {
            this.sink = sink;
            this.category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return sink.scopes?.Push(state);
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.None;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var entry = new LogEntry<TState>(logLevel, category, eventId, state, exception, formatter);
            using var writer = new StringWriter();
            sink.formatter!.Write(in entry, sink.scopes, writer);
            lock (sink.gate)
            {
                sink.text.Append(writer.ToString());
            }
        }
    }
}

// A device talking to a hub: its key pair, its cookie, and the calls of the protocol.
public sealed class HubClient
{
    private static int clients;
    private readonly HubFixture hub;

    public HubClient(HubFixture hub, HttpClient http)
    {
        this.hub = hub;
        Http = http;
        Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var n = Interlocked.Increment(ref clients);
        Ip = $"10.{n / 65536 % 256}.{n / 256 % 256}.{n % 256}";
    }

    public HttpClient Http { get; }
    public ECDsa Key { get; }
    // This device's address as the hub sees it (FakeRemoteIp).
    public string Ip { get; set; }
    public JsonObject Jwk => DeviceKeys.ToJwk(Key);
    public string? Cookie { get; set; }
    public string? DeviceId { get; set; }
    public string? AssociationId { get; set; }

    // `cancel` is the browser going away mid-request (P5-35).
    public async Task<HttpResponseMessage> Send(HttpMethod method, string path, JsonNode? body = null, Action<HttpRequestMessage>? configure = null, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(FakeRemoteIp.Header, Ip);
        if (method != HttpMethod.Get && method != HttpMethod.Head)
        {
            request.Headers.Add("X-BCentral-Request", "1");
        }
        if (Cookie is not null)
        {
            request.Headers.Add("Cookie", Cookie);
        }
        if (body is not null)
        {
            request.Content = new StringContent(Fields.Serialize(body), Encoding.UTF8, "application/json");
        }
        configure?.Invoke(request);
        var response = await Http.SendAsync(request, completion, cancel);
        TakeCookie(response);
        return response;
    }

    public Task<HttpResponseMessage> Get(string path)
    {
        return Send(HttpMethod.Get, path);
    }

    public Task<HttpResponseMessage> Post(string path, JsonNode? body = null)
    {
        return Send(HttpMethod.Post, path, body);
    }

    public Task<HttpResponseMessage> Delete(string path)
    {
        return Send(HttpMethod.Delete, path);
    }

    public static async Task<JsonObject> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return Fields.ParseObject(text);
    }

    public static async Task<JsonArray> JsonArray(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return (JsonArray)JsonNode.Parse(text)!;
    }

    public static async Task<string> Code(HttpResponseMessage response)
    {
        return Fields.RequireString(await Json(response), "code");
    }

    // The session cookie of a Set-Cookie answer, kept for the next calls.
    private void TakeCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return;
        }
        foreach (var value in values)
        {
            var pair = value.Split(';')[0];
            var name = pair[..pair.IndexOf('=')];
            if (name is Sessions.CookieName or Sessions.SetupCookieName)
            {
                Cookie = pair[(pair.IndexOf('=') + 1)..].Length == 0 ? null : pair;
            }
        }
    }

    public async Task<JsonObject> EnrollWithAdminPassword(string deviceName = "Thomas' laptop", string? password = null)
    {
        var response = await Post("/auth/enroll", new JsonObject
        {
            ["adminPassword"] = password ?? HubFixture.AdminPassword,
            ["deviceName"] = deviceName,
            ["publicKey"] = Jwk,
        });
        return await Enrolled(response);
    }

    public async Task<JsonObject> EnrollWithCode(string code, string deviceName = "Anne's iPad")
    {
        var response = await Post("/auth/enroll", new JsonObject
        {
            ["code"] = code,
            ["deviceName"] = deviceName,
            ["publicKey"] = Jwk,
        });
        return await Enrolled(response);
    }

    private async Task<JsonObject> Enrolled(HttpResponseMessage response)
    {
        var body = await Json(response);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            throw new InvalidOperationException($"enrol answered {(int)response.StatusCode}: {Fields.Serialize(body)}");
        }
        DeviceId = Fields.RequireString(body, "deviceId");
        AssociationId = Fields.RequireString(body, "associationId");
        return body;
    }

    // `forDeviceId`: a code that lets that enrolled device back in under its id (P5-10).
    public async Task<string> Invite(string? forDeviceId = null)
    {
        var response = await Post("/auth/invitations", forDeviceId is null ? null : new JsonObject { ["forDeviceId"] = forDeviceId });
        var body = await Json(response);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            throw new InvalidOperationException($"invitations answered {(int)response.StatusCode}: {Fields.Serialize(body)}");
        }
        return Fields.RequireString(body, "code");
    }

    public async Task<string> Challenge()
    {
        var response = await Get("/auth/challenge");
        return Fields.RequireString(await Json(response), "nonce");
    }

    // The challenge-response login; the cookie is taken on success.
    public async Task<HttpResponseMessage> Login(string? password = null, string? nonce = null, long? unixTime = null, ECDsa? signWith = null, string? deviceId = null, string? origin = null)
    {
        origin ??= hub.Origin;
        nonce ??= await Challenge();
        var time = unixTime ?? hub.Clock.Now.ToUnixTimeSeconds();
        var body = new JsonObject
        {
            ["deviceId"] = deviceId ?? DeviceId,
            ["unixTime"] = time,
            ["nonce"] = nonce,
            ["signature"] = DeviceKeys.Sign(signWith ?? Key, DeviceKeys.LoginMessage(nonce, origin, time)),
        };
        if (password is not null)
        {
            body["password"] = password;
        }
        return await Post("/auth/login", body);
    }

    public async Task<JsonObject> LoginOrThrow(string? password = null)
    {
        var response = await Login(password);
        var body = await Json(response);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"login answered {(int)response.StatusCode}: {Fields.Serialize(body)}");
        }
        return body;
    }

    // A fresh client of the same hub: another device.
    public HubClient Another()
    {
        return hub.NewClient();
    }

    // A push as the app does it (P4-16): every entry of this device that carries no signature yet
    // is signed with this device's key first. An entry of another device, or one already signed,
    // goes as it is — the tests of the rules build those by hand.
    public async Task<JsonObject> Push(JsonObject envelope)
    {
        SignOwn(envelope);
        var response = await Post("/sync/entries", envelope);
        var body = await Json(response);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"push answered {(int)response.StatusCode}: {Fields.Serialize(body)}");
        }
        return body;
    }

    public void SignOwn(JsonObject envelope)
    {
        if (envelope["entries"] is not JsonArray entries)
        {
            return;
        }
        foreach (var node in entries)
        {
            if (node is JsonObject entry && Fields.String(entry, "deviceId") == DeviceId && Fields.String(entry, "signature") is null)
            {
                entry["signature"] = Signing.SignEntry(Key, entry);
            }
        }
    }

    // The signature of `entry` by this device's key (the entry is not changed).
    public string Sign(JsonObject entry)
    {
        return Signing.SignEntry(Key, entry);
    }

    // Every entry of `envelope` signed by `key`, as the device `deviceId` would (its own entries
    // only when `deviceId` is given).
    public static void SignAll(JsonObject envelope, ECDsa key, string? deviceId = null)
    {
        foreach (var node in envelope["entries"]!.AsArray())
        {
            var entry = (JsonObject)node!;
            if (deviceId is null || Fields.String(entry, "deviceId") == deviceId)
            {
                entry["signature"] = Signing.SignEntry(key, entry);
            }
        }
    }

    // The walkthrough as this device's own journal: every entry re-stamped with its deviceId and
    // every id minted afresh (the hub treats a known id as a known fact, so two devices of one
    // fixture must not push the same ids), and signed with this device's key — the signature of
    // an entry is kept with its id, so a later call carries the same bytes (ECDSA signatures are
    // randomised; a test that compares what it pushed with what the hub holds needs them equal).
    // Id(original) translates the walkthrough's ids; the map is fixed on the first call so later
    // calls push the same journal again.
    public JsonObject OwnWalkthrough()
    {
        var envelope = Fixtures.Walkthrough();
        var ids = new List<string>();
        foreach (var name in new[] { "incidents", "register", "entries" })
        {
            foreach (var obj in envelope[name]!.AsArray())
            {
                ids.Add(Fields.RequireString((JsonObject)obj!, "id"));
            }
        }
        foreach (var id in ids)
        {
            if (!idMap.ContainsKey(id))
            {
                idMap[id] = Ulids.New();
            }
        }
        envelope["deviceId"] = DeviceId;
        foreach (var name in new[] { "incidents", "register", "entries" })
        {
            foreach (var node in envelope[name]!.AsArray())
            {
                var obj = (JsonObject)node!;
                foreach (var field in new[] { "id", "incidentId", "refersTo", "counterpartyId" })
                {
                    if (Fields.String(obj, field) is { } value && idMap.TryGetValue(value, out var mapped))
                    {
                        obj[field] = mapped;
                    }
                }
                if (name == "entries")
                {
                    obj["deviceId"] = DeviceId;
                }
                if (obj.ContainsKey("createdOnDevice"))
                {
                    obj["createdOnDevice"] = DeviceId;
                }
            }
        }
        foreach (var node in envelope["entries"]!.AsArray())
        {
            var entry = (JsonObject)node!;
            var id = Fields.RequireString(entry, "id");
            if (!signatures.TryGetValue(id, out var signature))
            {
                signature = Signing.SignEntry(Key, entry);
                signatures[id] = signature;
            }
            entry["signature"] = signature;
        }
        return envelope;
    }

    private readonly Dictionary<string, string> idMap = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> signatures = new(StringComparer.Ordinal);

    // This device's id for one of the walkthrough's ids (after OwnWalkthrough).
    public string Id(string original)
    {
        return idMap[original];
    }

    public static string NowPlus(TimeSpan delta)
    {
        return (DateTimeOffset.UtcNow + delta).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    public static MediaTypeHeaderValue JsonMedia => new("application/json") { CharSet = "utf-8" };
}

// Reads one SSE stream message by message. Since P5-29 every stream opens with a heartbeat and
// beats every 15 s whatever else it carries: a reader skips them unless it is opened with
// `heartbeats: true` (EventsTests, which reads them where they come).
public sealed class SseReader : IAsyncDisposable
{
    private readonly HttpResponseMessage response;
    private readonly StreamReader reader;
    private readonly bool heartbeats;

    private SseReader(HttpResponseMessage response, StreamReader reader, bool heartbeats)
    {
        this.response = response;
        this.reader = reader;
        this.heartbeats = heartbeats;
    }

    public static async Task<SseReader> Open(HubClient client, string path = "/events", Action<HttpRequestMessage>? configure = null, bool heartbeats = false)
    {
        var response = await client.Send(HttpMethod.Get, path, null, configure, HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"events answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
        var stream = await response.Content.ReadAsStreamAsync();
        return new SseReader(response, new StreamReader(stream, Encoding.UTF8), heartbeats);
    }

    public sealed record Message(long Id, string Event, JsonNode Data);

    // The next message, or null when the stream ended; waits at most `timeout` (Wait.Limit).
    public async Task<Message?> Next(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? Radio.Wait.Limit);
        long? id = null;
        string? eventName = null;
        string? data = null;
        while (true)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (line is null)
            {
                return null;
            }
            if (line.Length == 0)
            {
                if (eventName is not null && (heartbeats || eventName != BCentral.Hub.Events.EventNames.Heartbeat))
                {
                    return new Message(id ?? 0, eventName, JsonNode.Parse(data ?? "null")!);
                }
                id = null;
                eventName = null;
                data = null;
                continue;
            }
            if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = long.Parse(line[4..], CultureInfo.InvariantCulture);
            }
            else if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                eventName = line[7..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                data = line[6..];
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        reader.Dispose();
        response.Dispose();
        return ValueTask.CompletedTask;
    }
}
