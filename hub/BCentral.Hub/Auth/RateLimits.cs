namespace BCentral.Hub.Auth;

// Sliding windows of timestamps per key, in memory: request counts per IP and per device, failed
// logins per device and per IP (lockout), wrong code guesses (the association-wide pause). A
// restart forgets them, which costs nothing but a retry.
public sealed class RateLimits
{
    private readonly Dictionary<string, List<DateTimeOffset>> windows = new(StringComparer.Ordinal);
    private readonly object gate = new();

    // Records one hit and answers how many fall inside the window, this one included.
    public int Hit(string key, TimeSpan window, DateTimeOffset now)
    {
        lock (gate)
        {
            var list = Window(key, window, now);
            list.Add(now);
            return list.Count;
        }
    }

    public int Count(string key, TimeSpan window, DateTimeOffset now)
    {
        lock (gate)
        {
            return Window(key, window, now).Count;
        }
    }

    // Seconds until the oldest hit in the window leaves it (at least 1).
    public int RetryAfterSeconds(string key, TimeSpan window, DateTimeOffset now)
    {
        lock (gate)
        {
            var list = Window(key, window, now);
            if (list.Count == 0)
            {
                return 1;
            }
            return Math.Clamp((int)Math.Ceiling((list[0] + window - now).TotalSeconds), 1, (int)window.TotalSeconds);
        }
    }

    public void Clear(string key)
    {
        lock (gate)
        {
            windows.Remove(key);
        }
    }

    private List<DateTimeOffset> Window(string key, TimeSpan window, DateTimeOffset now)
    {
        if (!windows.TryGetValue(key, out var list))
        {
            list = [];
            windows[key] = list;
        }
        list.RemoveAll(at => at <= now - window);
        return list;
    }
}
