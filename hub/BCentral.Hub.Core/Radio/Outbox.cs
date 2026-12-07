using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;
using Microsoft.Extensions.Logging;

namespace BCentral.Hub.Core.Radio;

// The phases of one transmission (the contract's ActiveSend.phase). Preparing is the clock
// query before the first command; sending and awaiting_ack are "the radio has the payload",
// when a cancel is refused (P3-08).
public enum SendPhase
{
    Preparing,
    Sending,
    AwaitingAck,
}

// The transmission under way.
public sealed record ActiveSend(string MessageId, int Attempt, int MaxAttempts, SendPhase Phase, DateTimeOffset? DeadlineAt)
{
    public bool IsTransmitting => Phase is SendPhase.Sending or SendPhase.AwaitingAck;

    public static string PhaseWord(SendPhase phase)
    {
        return phase switch
        {
            SendPhase.Preparing => "preparing",
            SendPhase.Sending => "sending",
            SendPhase.AwaitingAck => "awaiting_ack",
            _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null),
        };
    }
}

public enum TransmitOutcome
{
    Delivered,
    GivenUp,
    // Cancelled while preparing: nothing was written.
    Cancelled,
}

// The outbox (the port of app/src/radio/outbox.svelte.ts, P0-05 / P1-01 / P3-08): walks one
// stored mesh message_out through the companion — CMD_SEND_TXT_MSG → RESP_CODE_SENT (`sent`) →
// PUSH_CODE_SEND_CONFIRMED with the expected ack (`delivered`); no receipt within the window →
// the same payload again with attempt + 1 and the same timestamp, up to the configured attempts,
// then `given_up`. Every transition is a status_change the hub writes. One transmission at a
// time: the send queue hands the messages over one by one.
//
// The sender timestamp is the companion's clock: the hub's clock plus the companion's offset off
// the supervisor's latest reading (P5-04: the one it keeps fresh every ClockSamplePeriod, not a
// reading of the outbox's own once per link, which went stale when the companion's clock was set
// or drifted), and never less than the previous timestamp + 1, so two sends in one second still
// go forward (meshguide's nextTimestamp, through P0-05).
//
// A transmission the hub's stop cuts short after the radio took the payload is closed with
// given_up "hub stopped" before the stop goes on (P5-04): never left at `sent`.
public sealed class Outbox
{
    private readonly RadioJournal journal;
    private readonly RadioOptions options;
    private readonly Func<CancellationToken, Task<CompanionClockSample>> companionClock;
    private readonly ILogger logger;
    private readonly object gate = new();
    private ActiveSend? active;
    private bool cancelled;
    private uint lastTimestamp;

    // `companionClock` is the supervisor's reading of the companion's clock (CompanionClockAsync).
    public Outbox(RadioJournal journal, RadioOptions options, Func<CancellationToken, Task<CompanionClockSample>> companionClock, ILogger logger)
    {
        this.journal = journal;
        this.options = options;
        this.companionClock = companionClock;
        this.logger = logger;
    }

    // The active send changed (phase, attempt, started, ended).
    public event Action? Changed;

    public ActiveSend? Active
    {
        get
        {
            lock (gate)
            {
                return active;
            }
        }
    }

    // The last sender timestamp handed out; 0 before the first send.
    public uint LastTimestamp
    {
        get
        {
            lock (gate)
            {
                return lastTimestamp;
            }
        }
    }

    public bool IsTransmitting(string messageId)
    {
        var current = Active;
        return current is not null && current.MessageId == messageId && current.IsTransmitting;
    }

    // Takes the message back while it is preparing: its transmission ends with Cancelled and
    // nothing is written. Refused (409 transmitting) once the radio has the payload. False when
    // the outbox does not hold the message.
    public bool Cancel(string messageId)
    {
        lock (gate)
        {
            if (active is null || active.MessageId != messageId)
            {
                return false;
            }
            if (active.IsTransmitting)
            {
                throw new RadioRefusedException(409, RadioErrorCodes.Transmitting, "The radio is transmitting this message; wait for the receipt or the give-up.");
            }
            cancelled = true;
            return true;
        }
    }

    private void SetActive(ActiveSend? value)
    {
        lock (gate)
        {
            active = value;
        }
        Changed?.Invoke();
    }

    // Transmits one message to `recipientKey` over `link`. `operatorName` goes on every status
    // change of this run (the operator of the request that caused it, or `hub`).
    public async Task<TransmitOutcome> TransmitAsync(Entry message, string recipientKey, string operatorName, CompanionLink link, CancellationToken cancellationToken)
    {
        var maxAttempts = Math.Max(1, options.MaxAttempts);
        lock (gate)
        {
            cancelled = false;
        }
        SetActive(new ActiveSend(message.Id, 0, maxAttempts, SendPhase.Preparing, null));
        // True from the first `sent` of this run until its end is written.
        var onAir = false;
        try
        {
            uint timestamp;
            try
            {
                timestamp = await NextTimestampAsync(cancellationToken);
            }
            catch (Exception error) when (error is CompanionException or FrameException)
            {
                if (WasCancelled())
                {
                    return TransmitOutcome.Cancelled;
                }
                journal.RecordStatus(message, Statuses.GivenUp, operatorName, Compose.Texts.SendFailed(error.Message));
                return TransmitOutcome.GivenUp;
            }
            if (WasCancelled())
            {
                logger.LogInformation("{Message} cancelled while preparing", message.Id);
                return TransmitOutcome.Cancelled;
            }
            var text = message.Text ?? "";
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                SetActive(new ActiveSend(message.Id, attempt, maxAttempts, SendPhase.Sending, null));
                Sent sent;
                try
                {
                    sent = await link.SendTextAsync(recipientKey, text, timestamp, (byte)attempt, TxtType.Plain, null, cancellationToken);
                }
                catch (CompanionErrorException error)
                {
                    onAir = false;
                    journal.RecordStatus(message, Statuses.GivenUp, operatorName, Compose.Texts.CompanionError(error.ErrorCode));
                    return TransmitOutcome.GivenUp;
                }
                catch (Exception error) when (error is CompanionException or FrameException or ArgumentException)
                {
                    // ArgumentException: the frame could not be built — a 160-byte text is a
                    // 173-byte payload, one over the 172-byte frame limit (see the P4-05 report).
                    onAir = false;
                    journal.RecordStatus(message, Statuses.GivenUp, operatorName, Compose.Texts.SendFailed(error.Message));
                    return TransmitOutcome.GivenUp;
                }
                logger.LogInformation("{Message} attempt {Attempt}/{Max} timestamp {Timestamp} accepted: ack {Ack}, est {Est} ms{Flood}",
                    message.Id, attempt + 1, maxAttempts, timestamp, sent.ExpectedAck.ToString("x", System.Globalization.CultureInfo.InvariantCulture), sent.EstTimeoutMs, sent.IsFlood ? ", flood" : "");
                // The first acceptance is `sent`; each resend is `sent` again with the attempt
                // as its text (P1-01).
                journal.RecordStatus(message, Statuses.Sent, operatorName, attempt == 0 ? null : Compose.Texts.Attempt(attempt + 1, maxAttempts));
                onAir = true;

                var window = options.AckWindow(sent.EstTimeoutMs);
                SetActive(new ActiveSend(message.Id, attempt, maxAttempts, SendPhase.AwaitingAck, journal.Now + window));
                var ack = await WaitForAckAsync(link, sent.ExpectedAck, window, cancellationToken);
                if (ack is not null)
                {
                    onAir = false;
                    journal.RecordStatus(message, Statuses.Delivered, operatorName, Compose.Texts.RoundTrip(ack.RoundTripMs));
                    return TransmitOutcome.Delivered;
                }
                logger.LogInformation("{Message} attempt {Attempt}/{Max}: no receipt within {Window} ms", message.Id, attempt + 1, maxAttempts, window.TotalMilliseconds);
            }
            onAir = false;
            journal.RecordStatus(message, Statuses.GivenUp, operatorName, Compose.Texts.NoAck(maxAttempts));
            return TransmitOutcome.GivenUp;
        }
        catch (OperationCanceledException) when (onAir)
        {
            // The hub is stopping with the payload on the air and no receipt yet. The chain allows
            // sent → given_up and given_up → sent by a retry (text-protocol.md), so the message
            // is closed here and stays visible with Retry; the operator is the hub, whose act it is.
            journal.RecordStatus(message, Statuses.GivenUp, Compose.HubOperator, Compose.Texts.HubStopped);
            logger.LogWarning("{Message} was on the air when the hub stopped: given up", message.Id);
            throw;
        }
        finally
        {
            SetActive(null);
        }
    }

    private bool WasCancelled()
    {
        lock (gate)
        {
            return cancelled;
        }
    }

    // The receipt with the expected ack code, or null when the window closed (or the link ended)
    // first. Receipts with another code (a late one for an earlier message) are logged and dropped.
    private async Task<Ack?> WaitForAckAsync(CompanionLink link, uint expectedAck, TimeSpan window, CancellationToken cancellationToken)
    {
        var deadline = journal.Now + window;
        for (; ; )
        {
            var remaining = deadline - journal.Now;
            if (remaining <= TimeSpan.Zero)
            {
                return null;
            }
            byte[] frame;
            try
            {
                frame = await link.WaitForPushAsync(Push.SendConfirmed, remaining, cancellationToken);
            }
            catch (CompanionTimeoutException)
            {
                return null;
            }
            catch (CompanionClosedException)
            {
                return null;
            }
            Ack ack;
            try
            {
                ack = Ack.Parse(frame);
            }
            catch (FrameException error)
            {
                logger.LogWarning("bad receipt frame dropped: {Error}", error.Message);
                continue;
            }
            if (ack.AckCode == expectedAck)
            {
                return ack;
            }
            logger.LogDebug("receipt {Ack} is not the awaited {Expected}; dropped", ack.AckCode, expectedAck);
        }
    }

    // The sender timestamp: hub seconds plus the companion's offset as the supervisor last read it
    // (companion seconds minus hub seconds at the reading), and at least one more than the last one.
    private async Task<uint> NextTimestampAsync(CancellationToken cancellationToken)
    {
        var reading = await companionClock(cancellationToken);
        var offset = (long)reading.EpochSeconds - reading.SampledAt.ToUnixTimeSeconds();
        logger.LogDebug("companion clock offset {Offset} s (read {SampledAt})", offset, Timestamps.Wire(reading.SampledAt));
        lock (gate)
        {
            var candidate = journal.Now.ToUnixTimeSeconds() + offset;
            var next = (uint)Math.Max(candidate, (long)lastTimestamp + 1);
            lastTimestamp = next;
            return next;
        }
    }
}
