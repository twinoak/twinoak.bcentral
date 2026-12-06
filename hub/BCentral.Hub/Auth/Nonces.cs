using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;

namespace BCentral.Hub.Auth;

public interface IClock
{
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
}

// Login nonces: 32 random bytes, 60 s, single use, this process's (a nonce from another hub or
// an earlier start is unknown). In memory: a restart invalidates them, which is the right thing.
public sealed class Nonces
{
    private readonly Dictionary<string, DateTimeOffset> issued = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public string Mint(DateTimeOffset now, out DateTimeOffset expiresAt)
    {
        var nonce = Base64Url.Random(32);
        expiresAt = now + Limits.NonceLifetime;
        lock (gate)
        {
            Prune(now);
            issued[nonce] = expiresAt;
        }
        return nonce;
    }

    // True once per nonce, and only while it is live; the nonce is gone either way.
    public bool Consume(string nonce, DateTimeOffset now)
    {
        lock (gate)
        {
            if (!issued.Remove(nonce, out var expiresAt))
            {
                return false;
            }
            return expiresAt > now;
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var pair in issued.Where(p => p.Value <= now).ToList())
        {
            issued.Remove(pair.Key);
        }
    }
}
