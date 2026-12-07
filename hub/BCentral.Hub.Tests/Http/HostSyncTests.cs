using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;
using BCentral.Hub.Tests.Radio;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// P5-04: the internet hub's clockTrust follows its host's NTP state. It has no agent and said
// `unknown` on everything, although its host runs NTP; now it asks the kernel (KernelClock) and
// says `ntp` while the host's clock is synchronised. The tests hand in the host's answer.
public sealed class HostSyncTests
{
    private static async Task<string?> ClockTrustOf(HubClient client)
    {
        return Fields.String(await HubClient.Json(await client.Get("/auth/me")), "clockTrust");
    }

    // The watcher logs a change just after it has handed it to the HostClock: wait for the line.
    private static Task Logged(HubFixture hub, string text)
    {
        return Wait.Until(() => hub.Logs.Lines.Any(line => line.Contains(text, StringComparison.Ordinal)), "the log line '" + text + "'");
    }

    [Fact]
    public async Task The_internet_hubs_clock_trust_is_ntp_while_its_host_is_synchronised_and_unknown_otherwise()
    {
        bool? host = true;
        using var hub = new HubFixture(HubOptions.RoleInternet, name: "hub") { HostSynchronised = () => host };
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        var hostClock = hub.Services.GetRequiredService<HostClock>();
        await Wait.Until(() => hostClock.ClockTrust == ClockTrusts.Ntp, "the host clock to read ntp");
        Assert.Equal(HostTimeSource.Ntp, hostClock.Current.Source);
        Assert.Equal(ClockTrusts.Ntp, await ClockTrustOf(admin));
        await Logged(hub, "host clock: synchronised (hub clockTrust ntp)");

        // The host loses its source: unknown within a poll, and never `manual`.
        host = false;
        await Wait.Until(() => hostClock.ClockTrust == ClockTrusts.Unknown, "the host clock to read unknown");
        Assert.Equal(ClockTrusts.Unknown, await ClockTrustOf(admin));
        await Logged(hub, "host clock: not synchronised (hub clockTrust unknown)");
        host = true;
        await Wait.Until(() => hostClock.ClockTrust == ClockTrusts.Ntp, "ntp again");

        // A host that stops saying (the call refused): unknown, as before P5-04.
        host = null;
        await Wait.Until(() => hostClock.ClockTrust == ClockTrusts.Unknown, "the host clock to read unknown again");
        await Logged(hub, "host clock: the host does not say (hub clockTrust unknown)");
    }

    [Fact]
    public async Task A_host_that_cannot_say_leaves_the_internet_hub_at_unknown()
    {
        using var hub = new HubFixture(HubOptions.RoleInternet, name: "hub");
        var admin = hub.NewClient();
        await admin.EnrollWithAdminPassword();
        await Wait.Until(() => hub.Logs.Lines.Any(line => line.Contains("host clock: the host does not say", StringComparison.Ordinal)), "the first reading");
        Assert.Equal(ClockTrusts.Unknown, await ClockTrustOf(admin));
    }

    // On a box the agent's reading is the one that counts: the host's own answer is never asked.
    [Fact]
    public async Task A_box_does_not_ask_its_kernel()
    {
        var asked = 0;
        using var box = new HubFixture(HubOptions.RoleBox, name: "gvf")
        {
            HostSynchronised = () =>
            {
                Interlocked.Increment(ref asked);
                return true;
            },
        };
        var admin = box.NewClient();
        await admin.EnrollWithAdminPassword();
        // Longer than a poll (2 s), with a status file that has no time block: still unknown.
        box.SetUplink(false);
        await Task.Delay(2500);
        Assert.Equal(0, Volatile.Read(ref asked));
        Assert.Equal(ClockTrusts.Unknown, await ClockTrustOf(admin));
        Assert.DoesNotContain(box.Logs.Lines, line => line.Contains("host clock:", StringComparison.Ordinal));
    }

    // The rule apart from the call: STA_UNSYNC clear and the maximum error under the kernel's 16 s.
    [Theory]
    [InlineData(0x0000, 0L, true)]
    [InlineData(0x2001, 500_000L, true)] // STA_PLL | STA_NANO, half a second of maximum error
    [InlineData(0x0040, 0L, false)] // STA_UNSYNC
    [InlineData(0x2041, 16_000_000L, false)]
    [InlineData(0x0000, 16_000_000L, false)]
    [InlineData(0x0000, 15_999_999L, true)]
    public void The_kernel_s_word_is_judged_by_the_unsync_bit_and_the_maximum_error(int status, long maxError, bool synchronised)
    {
        Assert.Equal(synchronised, KernelClock.Judge(status, maxError));
    }

    // The call itself: an answer on 64-bit Linux (the container the hub ships in), none elsewhere.
    [Fact]
    public void The_kernel_is_asked_on_Linux_only()
    {
        var answer = KernelClock.Synchronised();
        if (OperatingSystem.IsLinux() && IntPtr.Size == 8)
        {
            Assert.NotNull(answer);
        }
        else
        {
            Assert.Null(answer);
        }
    }
}
