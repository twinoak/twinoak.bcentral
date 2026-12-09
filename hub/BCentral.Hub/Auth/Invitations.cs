using System.Security.Cryptography;
using System.Text;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Auth;

// Enrolment codes: a 6-digit staff invitation (vouching, 5 minutes) or a 16-character base32 hub
// pairing code (the CLI, 24 hours). Single use; a code that has taken more than five wrong
// guesses dies; ten wrong guesses within fifteen minutes kill every open code and pause minting
// for fifteen minutes; at most three open invitation codes per minting device and ten per
// association (P5-02, CappedForSeconds). An enrol body cannot name a tenant, so the compare runs over every recent
// code hub-wide and in constant time, and a wrong guess counts against every open code: with one
// association per hub (phase 4) this is exactly the contract's rule.
public sealed class Invitations
{
    private const string PairingAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string GuessKey = "invitation-guesses";

    private readonly SqliteStore store;
    private readonly TimeProvider clock;
    private readonly RateLimits limits;
    private readonly TimeSpan staffLifetime;
    private readonly object gate = new();
    private DateTimeOffset? pausedUntil;
    // The devices a cap is refusing now, and until when (CapPauseBegins).
    private readonly Dictionary<string, DateTimeOffset> cappedUntil = new(StringComparer.Ordinal);

    public Invitations(SqliteStore store, TimeProvider clock, RateLimits limits, HubOptions options)
    {
        this.store = store;
        this.clock = clock;
        this.limits = limits;
        // The contract's five minutes, or shorter when the environment says so (HubOptions).
        staffLifetime = options.InvitationLifetime;
    }

    // Seconds until minting resumes, null while it is not paused.
    public int? PausedForSeconds()
    {
        lock (gate)
        {
            if (pausedUntil is null)
            {
                return null;
            }
            var left = pausedUntil.Value - clock.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                pausedUntil = null;
                return null;
            }
            return Math.Max(1, (int)Math.Ceiling(left.TotalSeconds));
        }
    }

    // The caps on open invitation codes (sync-protocol.md, "Devices, not passwords", P5-02): at
    // most Limits.OpenInvitationsPerDevice minted by one device and
    // Limits.OpenInvitationsPerAssociation in the association at any moment. Null while another
    // may be minted; else the seconds until one of the counting codes expires — for a cap that
    // is met, its soonest; the later of the two when both are met, since both must give way.
    // Pairing codes are the CLI's and are not counted.
    public int? CappedForSeconds(string associationId, string voucherDeviceId)
    {
        var now = clock.GetUtcNow();
        var open = store.OpenInvitations(associationId, Roles.Staff, now);
        var own = open.Where(i => i.VoucherDeviceId == voucherDeviceId).ToList();
        DateTimeOffset? until = null;
        if (own.Count >= Limits.OpenInvitationsPerDevice)
        {
            until = own[own.Count - Limits.OpenInvitationsPerDevice].ExpiresAt;
        }
        if (open.Count >= Limits.OpenInvitationsPerAssociation)
        {
            var association = open[open.Count - Limits.OpenInvitationsPerAssociation].ExpiresAt;
            until = until is null || association > until ? association : until;
        }
        if (until is null)
        {
            return null;
        }
        return Math.Max(1, (int)Math.Ceiling((until.Value - now).TotalSeconds));
    }

    // Whether this refusal is the one a cap's pause begins with (P5-17, open-questions 4.7): the
    // audit gets one row per pause, naming the device that hit the cap, not one per refused
    // request. A device's pause lasts until the moment the refusal named, and is over as soon as
    // the device mints again. Kept in memory: a hub that restarts in the middle of a pause
    // writes the row once more, which says no more than the truth.
    public bool CapPauseBegins(string voucherDeviceId, int cappedForSeconds)
    {
        var now = clock.GetUtcNow();
        lock (gate)
        {
            if (cappedUntil.TryGetValue(voucherDeviceId, out var until) && until > now)
            {
                return false;
            }
            cappedUntil[voucherDeviceId] = now + TimeSpan.FromSeconds(cappedForSeconds);
            return true;
        }
    }

    // `forDeviceId`: the device the voucher picked from the devices list (P5-10) — the code then
    // lets that device back in under its id with a new key, and no other code does.
    public (string Code, DateTimeOffset ExpiresAt) MintStaff(string associationId, string voucherDeviceId, string? forDeviceId = null)
    {
        lock (gate)
        {
            cappedUntil.Remove(voucherDeviceId);
        }
        var now = clock.GetUtcNow();
        var expiresAt = now + staffLifetime;
        var open = store.RecentInvitations(now).Where(i => !i.Used && !i.Dead && i.ExpiresAt > now).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
        string code;
        do
        {
            code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        }
        while (open.Contains(code));
        store.CreateInvitation(associationId, code, Roles.Staff, null, voucherDeviceId, now, expiresAt, forDeviceId);
        return (code, expiresAt);
    }

    // `name` is the box's short name: the internet hub lists the box under
    // https://<name>.box.<domain> when the code is redeemed.
    public (string Code, DateTimeOffset ExpiresAt) MintPairing(string associationId, string name)
    {
        var now = clock.GetUtcNow();
        var expiresAt = now + Limits.PairingLifetime;
        var chars = new char[16];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = PairingAlphabet[RandomNumberGenerator.GetInt32(PairingAlphabet.Length)];
        }
        var code = new string(chars);
        store.CreateInvitation(associationId, code, Roles.Hub, name, null, now, expiresAt);
        return (code, expiresAt);
    }

    public enum Outcome
    {
        Live,
        Used,
        Expired,
        Wrong,
        // Wrong, and the tenth in fifteen minutes: every open code is dead and minting paused.
        Paused,
    }

    public sealed record Redemption(Outcome Outcome, InvitationRow? Invitation);

    // Finds the offered code among the recent ones (constant-time compare, every code checked).
    public Redemption Redeem(string code)
    {
        var now = clock.GetUtcNow();
        var offered = Encoding.UTF8.GetBytes(code);
        InvitationRow? match = null;
        foreach (var row in store.RecentInvitations(now))
        {
            var stored = Encoding.UTF8.GetBytes(row.Code);
            var equal = stored.Length == offered.Length && CryptographicOperations.FixedTimeEquals(stored, offered);
            if (equal && (match is null || row.ExpiresAt > match.ExpiresAt))
            {
                match = row;
            }
        }
        if (match is null)
        {
            return new Redemption(WrongGuess(now), null);
        }
        if (match.Used)
        {
            return new Redemption(Outcome.Used, match);
        }
        if (match.Dead || match.ExpiresAt <= now)
        {
            return new Redemption(Outcome.Expired, match);
        }
        return new Redemption(Outcome.Live, match);
    }

    public void MarkUsed(InvitationRow invitation)
    {
        store.MarkInvitationUsed(invitation.AssociationId, invitation.Id, clock.GetUtcNow());
    }

    private Outcome WrongGuess(DateTimeOffset now)
    {
        store.CountWrongGuess(Limits.InvitationWrongGuessesAllowed);
        var guesses = limits.Hit(GuessKey, Limits.InvitationGuessWindow, now);
        if (guesses < Limits.InvitationGuessesBeforePause)
        {
            return Outcome.Wrong;
        }
        lock (gate)
        {
            pausedUntil = now + Limits.InvitationPause;
        }
        foreach (var associationId in store.RecentInvitations(now).Select(i => i.AssociationId).Distinct(StringComparer.Ordinal))
        {
            store.KillOpenInvitations(associationId);
            store.AppendAudit(associationId, AuditEvents.InvitationsPaused, now, detail: AuditEvents.TenWrongGuesses);
        }
        limits.Clear(GuessKey);
        return Outcome.Paused;
    }
}
