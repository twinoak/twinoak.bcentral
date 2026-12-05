using System.Net;
using System.Net.Sockets;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.Core.Radio.Transports;
using BCentral.Hub.FakeCompanion;
using Microsoft.Extensions.Logging;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// The supervisor against the fake companion over TCP: connect, the blind rule on a clock the test
// moves, reconnect after the fake drops the connection, reconnect with backoff while the fake is
// not there, and the configuration.
public sealed class RadioSupervisorTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(Epoch);
    private static readonly TimeSpan BlindAfter = TimeSpan.FromMinutes(2);

    private readonly ListLogger logger = new();
    private readonly ManualTime time = new(Start);
    private readonly List<RadioState> states = [];
    private readonly object gate = new();
    private FakeCompanionServer server = null!;
    private RadioSupervisor supervisor = null!;
    private int connectedEvents;

    public Task InitializeAsync()
    {
        // The companion's clock is an hour behind the hub's: the sync moves it forward.
        var script = new CompanionScript { Name = "Fake", Time = Epoch - 3600 };
        script.AddContact(HansKey, "Hans");
        script.AddContact(PeterKey, "Peter");
        server = new FakeCompanionServer(script, logger);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (supervisor is not null)
        {
            await supervisor.StopAsync(CancellationToken.None);
            supervisor.Dispose();
        }
        await server.StopAsync();
    }

    private RadioSupervisor Build(int port)
    {
        var options = new RadioOptions
        {
            Endpoint = new RadioEndpoint(TransportKind.Tcp, "127.0.0.1", port),
            BlindAfter = BlindAfter,
            ReconnectDelays = [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)],
            Tick = TimeSpan.FromMilliseconds(25),
            CommandTimeout = TimeSpan.FromSeconds(5),
        };
        var built = new RadioSupervisor(options, new Logger<RadioSupervisor>(logger), time);
        built.Changed += state =>
        {
            lock (gate)
            {
                states.Add(state);
            }
        };
        built.Connected += () => Interlocked.Increment(ref connectedEvents);
        return built;
    }

    private IReadOnlyList<RadioState> States
    {
        get
        {
            lock (gate)
            {
                return [.. states];
            }
        }
    }

    private async Task StartConnectedAsync()
    {
        server.Start();
        supervisor = Build(server.Port);
        await supervisor.StartAsync(CancellationToken.None);
        await Wait.Until(() => connectedEvents == 1, "the first connect");
    }

    [Fact]
    public async Task Connects_reads_the_identity_syncs_the_clock_and_lists_the_contacts()
    {
        await StartConnectedAsync();
        var state = supervisor.State;
        Assert.Equal(RadioConnection.Connected, state.Connection);
        Assert.True(state.IsConnected);
        Assert.Null(state.Reason);
        Assert.Null(state.Reconnecting);
        Assert.Equal("Fake", state.SelfInfo?.Name);
        Assert.Equal("v1.7.1", state.DeviceInfo?.FirmwareVersion);
        Assert.Equal(["Hans", "Peter"], state.Contacts.Select(contact => contact.Name));
        Assert.Equal(-3600, state.ClockDriftSeconds);
        Assert.Equal(Start, state.LastHeardAt);
        Assert.Equal($"tcp:127.0.0.1:{server.Port}", state.Transport);
        Assert.NotNull(supervisor.Link);
        Assert.Equal(
            [Cmd.DeviceQuery, Cmd.AppStart, Cmd.GetDeviceTime, Cmd.SetDeviceTime, Cmd.GetDeviceTime, Cmd.GetContacts],
            server.Script.Commands);
        Assert.Equal(Epoch, server.Script.Time);
        Assert.True(logger.Any("clock drift: companion was 3600 s behind the hub"));
        Assert.True(logger.Any("moved forward 3600 s"));
        Assert.True(logger.Any("connected (tcp:127.0.0.1"));
        Assert.Equal([RadioConnection.Connecting, RadioConnection.Connected, RadioConnection.Connected], States.Select(s => s.Connection));
    }

    [Fact]
    public async Task Goes_blind_when_nothing_is_heard_for_the_configured_time_and_back_on_a_frame()
    {
        await StartConnectedAsync();
        server.Silent = true;

        // Exactly the limit is still connected; one millisecond past it is blind.
        time.Advance(BlindAfter);
        supervisor.Refresh();
        Assert.Equal(RadioConnection.Connected, supervisor.State.Connection);
        time.Advance(TimeSpan.FromMilliseconds(1));
        await Wait.Until(() => supervisor.State.Connection == RadioConnection.Blind, "the blind flip from the tick");
        await Wait.Until(() => States.Any(s => s.Connection == RadioConnection.Blind), "a Changed snapshot saying blind");
        Assert.True(supervisor.State.IsConnected);

        // The next frame, a push, flips it back and moves LastHeardAt.
        server.Silent = false;
        var pushes = new List<byte[]>();
        supervisor.Pushed += frame => pushes.Add(frame);
        server.PushFrame(MsgWaitingFrame());
        await Wait.Until(() => supervisor.State.Connection == RadioConnection.Connected, "connected again after the push");
        Assert.Equal(time.GetUtcNow(), supervisor.State.LastHeardAt);
        Assert.Equal([MsgWaitingFrame()], pushes);
        Assert.Equal(RadioConnection.Connected, States[^1].Connection);
    }

    [Fact]
    public async Task Reconnects_with_backoff_after_the_fake_drops_the_connection()
    {
        await StartConnectedAsync();
        var before = States.Count;
        server.DropConnections();
        await Wait.Until(() => connectedEvents == 2, "the second connect");
        Assert.Equal(2, server.Accepted);
        Assert.Equal(RadioConnection.Connected, supervisor.State.Connection);
        Assert.Null(supervisor.State.Reason);

        var after = States.Skip(before).ToList();
        var lost = after.First();
        Assert.Equal(RadioConnection.Disconnected, lost.Connection);
        Assert.Equal(DisconnectReason.Lost, lost.Reason);
        var waiting = after.First(s => s.Reconnecting?.NextAttemptAt is not null);
        Assert.Equal(1, waiting.Reconnecting!.Attempt);
        Assert.Equal(Start + TimeSpan.FromMilliseconds(100), waiting.Reconnecting.NextAttemptAt);
        Assert.Equal(DisconnectReason.Lost, waiting.Reason);
        Assert.Contains(after, s => s.Connection == RadioConnection.Connecting);
        Assert.True(logger.Any("link closed by the companion"));
        Assert.True(logger.Any("reconnect (tcp:127.0.0.1"));
        Assert.True(logger.Any("attempt 1 in 100 ms"));
        // Contacts were read again on the new link.
        Assert.Equal(2, server.Script.Commands.Count(code => code == Cmd.GetContacts));
    }

    [Fact]
    public async Task Retries_with_the_backoff_while_the_companion_is_not_there_and_connects_when_it_appears()
    {
        var port = FreePort();
        supervisor = Build(port);
        await supervisor.StartAsync(CancellationToken.None);
        await Wait.Until(() => States.Any(s => s.Reconnecting?.Attempt == 3), "the third attempt to be scheduled");
        Assert.True(logger.Any("attempt 2 in 100 ms"));
        Assert.True(logger.Any("attempt 3 in 200 ms"));
        Assert.True(logger.Any("attempt 1 failed"));
        Assert.Equal(RadioConnection.Disconnected, supervisor.State.Connection);

        server.Start(port);
        await Wait.Until(() => connectedEvents == 1, "the connect once the fake listens");
        Assert.Equal(RadioConnection.Connected, supervisor.State.Connection);
        Assert.Null(supervisor.State.Reconnecting);
    }

    [Fact]
    public async Task A_device_that_is_not_a_companion_is_closed_and_retried()
    {
        server.Script.Broken = true;
        server.Start();
        supervisor = Build(server.Port);
        await supervisor.StartAsync(CancellationToken.None);
        await Wait.Until(() => server.Accepted >= 2, "a second attempt after the identity query failed");
        Assert.True(logger.Any("identity query failed: companion answered ERR 1"));
        Assert.Equal(0, connectedEvents);
        server.Script.Broken = false;
        await Wait.Until(() => connectedEvents == 1, "the connect once the fake behaves");
    }

    [Fact]
    public async Task Stopping_closes_the_link_and_the_connection()
    {
        await StartConnectedAsync();
        await supervisor.StopAsync(CancellationToken.None);
        Assert.Equal(RadioConnection.Disconnected, supervisor.State.Connection);
        Assert.Null(supervisor.Link);
        await Wait.Until(() => server.OpenConnections == 0, "the fake to see the close");
    }

    [Fact]
    public async Task Refreshing_the_contacts_on_demand_reads_the_list_again()
    {
        await StartConnectedAsync();
        server.Script.AddContact(StaffKey, "Anne");
        var contacts = await supervisor.RefreshContactsAsync();
        Assert.Equal(["Hans", "Peter", "Anne"], contacts.Select(contact => contact.Name));
        Assert.Equal(["Hans", "Peter", "Anne"], supervisor.State.Contacts.Select(contact => contact.Name));
    }

    [Fact]
    public async Task With_no_radio_configured_the_supervisor_does_nothing_and_says_so()
    {
        supervisor = new RadioSupervisor(new RadioOptions(), new Logger<RadioSupervisor>(logger), time);
        Assert.False(supervisor.HasRadio);
        await supervisor.StartAsync(CancellationToken.None);
        // BackgroundService.StartAsync schedules ExecuteAsync; its one log line follows at once.
        await Wait.Until(() => logger.Any("radio: none configured"), "the no-radio line");
        await supervisor.ExecuteTask!;
        Assert.Equal(RadioConnection.Disconnected, supervisor.State.Connection);
        Assert.Equal("none", supervisor.State.Transport);
        Assert.Empty(States);
    }

    [Fact]
    public void The_endpoint_is_parsed_from_BCENTRAL_RADIO()
    {
        Assert.Null(RadioEndpoint.Parse(null));
        Assert.Null(RadioEndpoint.Parse(""));
        Assert.Null(RadioEndpoint.Parse("none"));
        Assert.Equal(new RadioEndpoint(TransportKind.Serial, "/dev/ttyACM0", 0), RadioEndpoint.Parse("serial:/dev/ttyACM0"));
        Assert.Equal(new RadioEndpoint(TransportKind.Tcp, "localhost", 5000), RadioEndpoint.Parse("tcp:localhost:5000"));
        Assert.Equal("tcp:localhost:5000", RadioEndpoint.Parse("tcp:localhost:5000")!.ToString());
        Assert.Equal("serial:/dev/ttyACM0", RadioEndpoint.Parse("serial:/dev/ttyACM0")!.ToString());
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("serial:"));
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("tcp:localhost"));
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("tcp:localhost:70000"));
        Assert.Throws<ArgumentException>(() => RadioEndpoint.Parse("usb:/dev/ttyACM0"));
        Assert.IsType<TcpTransport>(RadioEndpoint.Parse("tcp:localhost:5000")!.CreateTransport());
        Assert.IsType<SerialTransport>(RadioEndpoint.Parse("serial:COM3")!.CreateTransport());
    }

    [Fact]
    public void The_options_come_from_the_environment_with_the_P1_07_defaults()
    {
        var options = RadioOptions.FromEnvironment(name => name switch
        {
            RadioOptions.RadioVariable => "tcp:localhost:5000",
            RadioOptions.BlindMinutesVariable => "5",
            _ => null,
        });
        Assert.True(options.HasRadio);
        Assert.Equal(TimeSpan.FromMinutes(5), options.BlindAfter);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)], options.ReconnectDelays);

        var defaults = RadioOptions.FromEnvironment(_ => null);
        Assert.False(defaults.HasRadio);
        Assert.Equal(TimeSpan.FromMinutes(15), defaults.BlindAfter);
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.BlindMinutesVariable ? "0" : null));
        Assert.Throws<ArgumentException>(() => RadioOptions.FromEnvironment(name => name == RadioOptions.BlindMinutesVariable ? "soon" : null));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
