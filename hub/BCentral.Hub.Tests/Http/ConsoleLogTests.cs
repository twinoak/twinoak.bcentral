using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using BCentral.Hub.FakeCompanion;
using BCentral.Hub.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using Xunit;
using Wait = BCentral.Hub.Tests.Radio.Wait;

namespace BCentral.Hub.Tests.Http;

// P5-38 (open-questions 4.56): the hub's console log is one line per record, and text from
// outside — a request's path, a radio message, an exception's message — cannot start a line.
// Every test reads the console output as lines (HubFixture.ConsoleLog: the records through the
// formatter the hub's console options name).
public sealed class ConsoleLogTests
{
    // What a forged record would look like: a line that begins as the hub's own do.
    private const string Forged = "2026-12-20T10:00:00.000Z info bcentral: device 01JFORGED enrolled by admin";

    private static readonly Regex RecordStart = new(ConsoleSink.RecordStart, RegexOptions.CultureInvariant);

    // Every line is a record's first line (time, level, category) or a continuation that begins
    // with white space: no third kind.
    private static void AssertWellFormed(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            Assert.True(RecordStart.IsMatch(line) || line.StartsWith("    ", StringComparison.Ordinal), "neither a record nor a continuation: " + line);
            Assert.DoesNotContain(line, c => c < ' ' || (c >= '\u007F' && c <= '\u009F') || c == '\u2028' || c == '\u2029');
        }
    }

    [Fact]
    public void The_hub_s_console_is_written_by_its_own_formatter_whatever_the_configuration_says()
    {
        using var hub = new HubFixture(HubOptions.RoleInternet, extra: new Dictionary<string, string> { ["Logging:Console:FormatterName"] = "simple" });
        _ = hub.Services;
        Assert.Equal(OneLineConsoleFormatter.FormatterName, hub.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName);
        Assert.Equal(OneLineConsoleFormatter.FormatterName, hub.ConsoleLog.FormatterName);
        Assert.Single(hub.Services.GetServices<ConsoleFormatter>(), formatter => formatter is OneLineConsoleFormatter);
        // The start-up record, as a line.
        var started = Assert.Single(hub.ConsoleLog.Lines, line => line.Contains(": bcentral hub ", StringComparison.Ordinal));
        Assert.Matches(ConsoleSink.RecordStart, started);
        Assert.Contains(" info ", started, StringComparison.Ordinal);
        AssertWellFormed(hub.ConsoleLog.Lines);
    }

    // `bcentral serve` without a test's hand in it: the console provider is there, and it is
    // told to use the hub's formatter.
    [Fact]
    public void The_served_hub_keeps_the_console_provider_and_names_its_formatter()
    {
        var data = Path.Combine(Path.GetTempPath(), "bcentral-console-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var app = HubHost.Build([], b => b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BCENTRAL_DATA"] = data,
                ["BCENTRAL_CONTRACT"] = Fixtures.ContractDirectory,
                ["BCENTRAL_PUBLIC_URL"] = HubFixture.PublicUrl,
                ["BCENTRAL_STAFF_PASSWORD_HASH"] = BCentral.Hub.Auth.Passwords.Hash(HubFixture.StaffPassword, 1000),
                ["BCENTRAL_ADMIN_PASSWORD_HASH"] = BCentral.Hub.Auth.Passwords.Hash(HubFixture.AdminPassword, 1000),
            }));
            try
            {
                Assert.Contains(app.Services.GetServices<ILoggerProvider>(), provider => provider is ConsoleLoggerProvider);
                Assert.Equal(OneLineConsoleFormatter.FormatterName, app.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName);
            }
            finally
            {
                ((IDisposable)app).Dispose();
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(data, recursive: true);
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

    [Fact]
    public void A_record_whose_argument_holds_CR_LF_an_ANSI_escape_U_2028_and_a_backslash_is_one_line_with_each_escaped()
    {
        using var hub = new HubFixture();
        var logger = hub.Services.GetRequiredService<ILoggerFactory>().CreateLogger("P5-38.one-line");
        var before = hub.ConsoleLog.Lines.Count(line => line.Contains("P5-38.one-line", StringComparison.Ordinal));
        Assert.Equal(0, before);

        logger.LogWarning("heard {Text} from {Who}", "a\rb\nc\u001b[31mred\u2028d\\e\r\n" + Forged, "Hans");

        var line = Assert.Single(hub.ConsoleLog.Lines, l => l.Contains("P5-38.one-line", StringComparison.Ordinal));
        Assert.Matches(ConsoleSink.RecordStart, line);
        Assert.EndsWith(" warn P5-38.one-line: heard a\\rb\\nc\\u001B[31mred\\u2028d\\\\e\\r\\n" + Forged + " from Hans", line, StringComparison.Ordinal);
        Assert.DoesNotContain(hub.ConsoleLog.Lines, l => l.StartsWith(Forged, StringComparison.Ordinal));
        AssertWellFormed(hub.ConsoleLog.Lines);
    }

    // Alert 19's line (Middleware.cs, StoreBusy): the request's decoded path goes into the log.
    // The path holds %0A and, after it, text shaped like a record of the hub's own. The store is
    // held busy and the session's slide is due, so the request is answered 503 store_unavailable
    // — and the hub's log grows by exactly one record for it, on one line.
    [Fact]
    public async Task A_path_with_a_line_feed_and_a_record_s_shape_answered_503_adds_exactly_one_record()
    {
        using var hub = new HubFixture(HubOptions.RoleBox, name: "gvf");
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        Assert.Equal(HttpStatusCode.OK, (await admin.Get("/sync/summary")).StatusCode);
        // The session's slide (a write) is due on the next request.
        hub.Clock.Offset += Limits.SessionSlideEvery + TimeSpan.FromMinutes(1);

        const string marker = "P5-38-PATH";
        var path = "/admin/devices/" + Uri.EscapeDataString(marker + "\r\n" + Forged);
        Assert.Contains("%0A", path, StringComparison.Ordinal);
        var recordsBefore = hub.ConsoleLog.Records.Count;

        hub.Store.Writers.Wait = TimeSpan.FromMilliseconds(300);
        using var inside = new ManualResetEventSlim();
        using var mayGo = new ManualResetEventSlim();
        Exception? holderFailed = null;
        var holder = new Thread(() =>
        {
            try
            {
                hub.Store.Transact(_ =>
                {
                    inside.Set();
                    Assert.True(mayGo.Wait(Wait.Limit));
                });
            }
            catch (Exception error)
            {
                holderFailed = error;
            }
        });
        holder.Start();
        try
        {
            Assert.True(inside.Wait(Wait.Limit));
            var refused = await admin.Delete(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.Equal(ErrorCodes.StoreUnavailable, await HubClient.Code(refused));
        }
        finally
        {
            mayGo.Set();
            Assert.True(holder.Join(Wait.Limit));
        }
        Assert.Null(holderFailed);

        var lines = hub.ConsoleLog.Lines;
        AssertWellFormed(lines);
        // No line begins as the forged record does; the text is there, inside a record.
        Assert.DoesNotContain(lines, line => line.StartsWith(Forged, StringComparison.Ordinal));
        var about = lines.Where(line => line.Contains(marker, StringComparison.Ordinal)).ToList();
        Assert.All(about, line => Assert.Matches(ConsoleSink.RecordStart, line));
        // The hub's own record of it: one, with the path's line break written out.
        var own = Assert.Single(about, line => line.Contains("answered 503 store_unavailable", StringComparison.Ordinal));
        Assert.Contains(" warn ", own, StringComparison.Ordinal);
        Assert.Contains(": DELETE /admin/devices/" + marker + "\\r\\n" + Forged + ": ", own, StringComparison.Ordinal);
        // ASP.NET's records of the request (its start and end, at Information) name the path too
        // and are one line each; besides them the request added the one record above, no more.
        var grown = hub.ConsoleLog.Records.Skip(recordsBefore).Where(line => line.Contains(marker, StringComparison.Ordinal)).ToList();
        Assert.Single(grown, line => !Regex.IsMatch(line, @"^\S+ \w{4} Microsoft\."));
    }

    // The radio is the other way in: anybody with a MeshCore radio can send the box a text, and
    // the inbox logs the text of a message it drops.
    [Fact]
    public async Task A_radio_message_from_an_unknown_prefix_with_a_line_feed_in_its_text_is_one_record()
    {
        await using var rig = await RadioRig.StartAsync();
        var stranger = string.Concat(Enumerable.Repeat("c3", 32));
        const string marker = "P5-38-RADIO";

        rig.Fake.Receive(stranger, marker + "\n" + Forged, rig.Script.Time + 1);

        await Wait.Until(() => rig.Hub.ConsoleLog.Lines.Any(line => line.Contains("not in the contact list; dropped", StringComparison.Ordinal)), "the inbox to say it dropped the message");
        var lines = rig.Hub.ConsoleLog.Lines;
        AssertWellFormed(lines);
        Assert.DoesNotContain(lines, line => line.StartsWith(Forged, StringComparison.Ordinal));
        var about = lines.Where(line => line.Contains(marker, StringComparison.Ordinal)).ToList();
        var record = Assert.Single(about);
        Assert.Matches(ConsoleSink.RecordStart, record);
        Assert.EndsWith("message from unknown prefix c3c3c3c3c3c3 not in the contact list; dropped: " + marker + "\\n" + Forged, record, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exception_whose_message_holds_a_line_feed_is_one_record_line_and_its_frames_are_indented()
    {
        using var hub = new HubFixture();
        var logger = hub.Services.GetRequiredService<ILoggerFactory>().CreateLogger("P5-38.exception");
        Exception caught;
        try
        {
            try
            {
                throw new IOException("the peer said:\r\n" + Forged);
            }
            catch (IOException inner)
            {
                throw new InvalidOperationException("round failed\n" + Forged, inner);
            }
        }
        catch (InvalidOperationException error)
        {
            caught = error;
        }
        var before = hub.ConsoleLog.Lines.Count;

        logger.LogError(caught, "peer round with {Peer} failed", "hub\u2028two");
        logger.LogInformation("after");

        var lines = hub.ConsoleLog.Lines.Skip(before).ToList();
        // Other categories may write meanwhile: the record is from its first line to the next
        // line that starts a record.
        var start = lines.FindIndex(line => line.Contains(" fail P5-38.exception: ", StringComparison.Ordinal));
        Assert.True(start >= 0);
        var record = new List<string> { lines[start] };
        for (var i = start + 1; i < lines.Count && lines[i].StartsWith("    ", StringComparison.Ordinal); i++)
        {
            record.Add(lines[i]);
        }
        Assert.Matches(ConsoleSink.RecordStart, record[0]);
        Assert.EndsWith(
            " fail P5-38.exception: peer round with hub\\u2028two failed | System.InvalidOperationException: round failed\\n" + Forged
                + " ---> System.IO.IOException: the peer said:\\r\\n" + Forged,
            record[0],
            StringComparison.Ordinal);
        // The frames: continuation lines, the inner exception's under its own marker.
        Assert.True(record.Count >= 4, string.Join("\n", record));
        Assert.StartsWith("    at ", record[1], StringComparison.Ordinal);
        Assert.Contains("    ---> System.IO.IOException", record);
        Assert.All(record.Skip(1), line => Assert.True(line.StartsWith("    at ", StringComparison.Ordinal) || line.StartsWith("    ---", StringComparison.Ordinal), line));
        Assert.Single(hub.ConsoleLog.Lines, line => line.EndsWith(" info P5-38.exception: after", StringComparison.Ordinal));
        Assert.DoesNotContain(hub.ConsoleLog.Lines, line => line.StartsWith(Forged, StringComparison.Ordinal));
        AssertWellFormed(hub.ConsoleLog.Lines);
    }

    // The escaping is the formatter's and nobody else's: no call site in the hub cleans its own
    // arguments, so none can forget to.
    [Fact]
    public void The_formatter_is_the_only_place_in_the_hub_that_calls_LogText()
    {
        var hub = Path.GetFullPath(Path.Combine(Fixtures.ContractDirectory, "..", "hub"));
        var callers = new List<string>();
        foreach (var project in new[] { "BCentral.Hub", "BCentral.Hub.Core" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(hub, project), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(hub, file).Replace('\\', '/');
                if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
                {
                    continue;
                }
                if (Regex.IsMatch(File.ReadAllText(file), @"\bLogText\s*\."))
                {
                    callers.Add(relative);
                }
            }
        }
        Assert.Equal(["BCentral.Hub/Http/OneLineConsoleFormatter.cs"], callers);
    }

    // Alert 8 (ControlPort.cs): the fake companion logs the control line it was sent. A line is
    // read to its line feed, so that cannot be in it; every other control character can.
    [Fact]
    public async Task The_fake_companion_s_control_line_is_logged_as_one_line_with_its_control_characters_escaped()
    {
        using var output = new StringWriter();
        var commands = new List<string>();
        await using var control = new ControlPort(
            (line, _) =>
            {
                commands.Add(line);
                return Task.CompletedTask;
            },
            new ConsoleLineLogger(output));
        control.Start(0, IPAddress.Loopback);

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, control.Port);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("sends \u001b[2J\u2028" + Forged + "\\\u0085x\n"));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            Assert.Equal("ok\n", await reader.ReadToEndAsync());
        }
        await control.StopAsync();

        Assert.Equal(["sends \u001b[2J\u2028" + Forged + "\\\u0085x"], commands);
        var lines = output.ToString().Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains("control port on 127.0.0.1:", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(" control: sends \\u001B[2J\\u2028" + Forged + "\\\\\\u0085x", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.StartsWith(Forged, StringComparison.Ordinal));
    }
}
