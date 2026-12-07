using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Radio.Protocol;
using BCentral.Hub.Core.Radio.Transports;
using BCentral.Hub.FakeCompanion;
using Xunit;
using static BCentral.Hub.FakeCompanion.CompanionFrames;

namespace BCentral.Hub.Tests.Radio;

// CompanionLink over TcpTransport against the fake companion on a loopback port: command and
// response, the push inbox, the next-message drain, the delivery receipt, a dropped connection.
public sealed class TcpLinkTests : IAsyncLifetime
{
    private readonly ListLogger logger = new();
    private FakeCompanionServer server = null!;
    private TcpTransport transport = null!;
    private CompanionLink link = null!;

    public async Task InitializeAsync()
    {
        var script = new CompanionScript { Name = "Fake", AckDelay = TimeSpan.FromMilliseconds(50) };
        script.AddContact(HansKey, "Hans");
        script.AddContact(PeterKey, "Peter");
        server = new FakeCompanionServer(script, logger);
        server.Start();
        transport = new TcpTransport("127.0.0.1", server.Port, logger);
        await transport.ConnectAsync(CancellationToken.None);
        // The connect returns when the kernel has the connection; the fake's accept loop holds it
        // a moment later, and a push sent in between goes to nobody (seen once in fifty runs,
        // P5-04: `A_message_from_a_contact…` pushes before any command has been exchanged).
        await Wait.Until(() => server.OpenConnections == 1, "the fake to hold the connection");
        link = new CompanionLink(transport, new CompanionLinkOptions { DefaultTimeout = TimeSpan.FromSeconds(5) }, logger);
        link.Start();
    }

    public async Task DisposeAsync()
    {
        await transport.DisconnectAsync();
        await server.StopAsync();
    }

    [Fact]
    public async Task Command_and_response_over_TCP()
    {
        var identity = await link.QueryAsync("BCentral");
        Assert.Equal("Fake", identity.Self.Name);
        Assert.Equal(StaffKey, identity.Self.PublicKey);
        Assert.Equal("v1.7.1", identity.Device?.FirmwareVersion);
        Assert.Equal(200, identity.Device?.MaxContacts);
        Assert.Equal(["Hans", "Peter"], (await link.GetContactsAsync()).Select(contact => contact.Name));
        Assert.Equal(new SetTimeResult(Epoch, Epoch + 10, Epoch + 10), await link.SetTimeAsync(Epoch + 10));
        Assert.Equal([Cmd.DeviceQuery, Cmd.AppStart, Cmd.GetContacts, Cmd.GetDeviceTime, Cmd.SetDeviceTime, Cmd.GetDeviceTime], server.Script.Commands);
    }

    [Fact]
    public async Task A_message_from_a_contact_is_a_push_then_a_drain()
    {
        var pushes = new List<byte[]>();
        link.PushReceived += frame => pushes.Add(frame);
        server.Receive(HansKey, "Nr 4 tørt nu", Epoch + 5, snr: 3.5);
        var waiting = await link.WaitForPushAsync(Push.MsgWaiting);
        Assert.Equal(MsgWaitingFrame(), waiting);
        Assert.Equal([MsgWaitingFrame()], pushes);

        var first = await link.NextMessageAsync();
        Assert.Equal(NextMessageKind.Contact, first.Kind);
        Assert.Equal(new ContactMessage(3, 3.5, HansKey[..12], 0, 0, Epoch + 5, "Nr 4 tørt nu"), first.Message);
        Assert.Equal(NextMessage.Empty, await link.NextMessageAsync());
        Assert.Equal(2, server.Script.Syncs);
        Assert.Empty(link.Inbox);
    }

    [Fact]
    public async Task SENT_comes_at_once_and_the_receipt_after_the_configured_delay()
    {
        var sent = await link.SendTextAsync(HansKey, "Meld status", Epoch);
        Assert.Equal(FirstAck, sent.ExpectedAck);
        var ack = Ack.Parse(await link.WaitForPushAsync(Push.SendConfirmed, TimeSpan.FromSeconds(5)));
        Assert.Equal(FirstAck, ack.AckCode);
        Assert.Equal("Meld status", server.Script.Sends.Single().Text);
    }

    [Fact]
    public async Task With_no_receipt_the_wait_for_the_ack_times_out()
    {
        server.Script.AckDelay = null;
        await link.SendTextAsync(HansKey, "Meld status", Epoch);
        await Assert.ThrowsAsync<CompanionTimeoutException>(() => link.WaitForPushAsync(Push.SendConfirmed, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task A_silent_companion_times_the_command_out()
    {
        server.Silent = true;
        await Assert.ThrowsAsync<CompanionTimeoutException>(() => link.GetTimeAsync(TimeSpan.FromMilliseconds(200)));
        await Wait.Until(() => server.Dropped == 1, "the fake to count the dropped frame");
        server.Silent = false;
        Assert.Equal(Epoch, await link.GetTimeAsync());
    }

    [Fact]
    public async Task A_dropped_connection_closes_the_link()
    {
        await link.GetTimeAsync();
        Exception? failure = new InvalidOperationException("not yet");
        link.Closed += error => failure = error;
        server.DropConnections();
        await link.Completion;
        Assert.True(link.IsClosed);
        Assert.Null(failure);
        await Assert.ThrowsAsync<CompanionClosedException>(() => link.GetTimeAsync());
        await Wait.Until(() => server.OpenConnections == 0, "the fake to forget the connection");
    }

    [Fact]
    public async Task The_transport_connects_again_after_a_disconnect()
    {
        await link.GetTimeAsync();
        await transport.DisconnectAsync();
        await link.Completion;
        await transport.ConnectAsync(CancellationToken.None);
        var again = new CompanionLink(transport, logger: logger);
        again.Start();
        Assert.Equal(Epoch, await again.GetTimeAsync());
        Assert.Equal(2, server.Accepted);
    }
}
