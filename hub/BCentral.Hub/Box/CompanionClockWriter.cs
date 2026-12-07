using BCentral.Hub.Core.Radio;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// On a box: every new reading of the companion's clock (RadioSupervisor, on connect and every
// minute) is written to companion-clock.json under the hub's data directory — the contract's
// CompanionClock shape, with "not known" spelled as the agent reads it
// (CompanionClockSample.ToAgentFile) — for the box agent to hand to chrony as the GNSS reference clock
// (P4-15). The file is removed when the radio is disconnected, so the agent never feeds a
// reading from a companion that is gone. On the internet hub nothing is written.
public sealed class CompanionClockWriter
{
    private readonly BoxFiles files;
    private readonly ILogger<CompanionClockWriter> logger;
    private readonly object gate = new();
    private DateTimeOffset? written;

    public CompanionClockWriter(RadioSupervisor radio, BoxFiles files, HubOptions options, ILogger<CompanionClockWriter> logger)
    {
        this.files = files;
        this.logger = logger;
        if (options.IsBox && radio.HasRadio)
        {
            radio.Changed += Follow;
        }
    }

    private void Follow(RadioState state)
    {
        try
        {
            lock (gate)
            {
                var sample = state.IsConnected ? state.CompanionClock : null;
                if (sample is null)
                {
                    if (written is not null)
                    {
                        files.Delete(files.CompanionClock);
                        written = null;
                    }
                    return;
                }
                if (written == sample.SampledAt)
                {
                    return;
                }
                files.WriteJson(files.CompanionClock, sample.ToAgentFile());
                written = sample.SampledAt;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("companion clock not written for the agent: {Error}", error.Message);
        }
    }
}
