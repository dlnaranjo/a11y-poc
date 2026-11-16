using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace A11y.Api;

/// <summary>
/// Browser sessions for the web interface: after the API key is checked once, the browser gets an opaque random token in a cookie
/// (HttpOnly, SameSite=Strict), so the key itself is never kept in the page or in the address. Sessions live in memory and expire.
/// </summary>
public sealed class SessionStore
{
    public const string CookieName = "a11y_session";

    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new(StringComparer.Ordinal);
    private readonly int _maxSessions;

    public SessionStore(TimeSpan lifetime, int maxSessions = 100)
    {
        Lifetime = lifetime;
        _maxSessions = Math.Max(maxSessions, 1);
    }

    public TimeSpan Lifetime { get; }

    public string Create()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var expired in _sessions.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToList())
        {
            _sessions.TryRemove(expired, out _);
        }

        while (_sessions.Count >= _maxSessions)
        {
            var oldest = _sessions.OrderBy(pair => pair.Value).First().Key;
            _sessions.TryRemove(oldest, out _);
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _sessions[token] = now + Lifetime;
        return token;
    }

    public bool IsValid(string? token)
    {
        if (string.IsNullOrEmpty(token) || !_sessions.TryGetValue(token, out var expires))
        {
            return false;
        }

        if (expires > DateTimeOffset.UtcNow)
        {
            return true;
        }

        _sessions.TryRemove(token, out _);
        return false;
    }

    public void Remove(string? token)
    {
        if (!string.IsNullOrEmpty(token))
        {
            _sessions.TryRemove(token, out _);
        }
    }
}

/// <summary>Slows down guessing of the API key: after too many wrong keys from one address in a minute, sign in is refused for the rest of the minute.</summary>
public sealed class LoginThrottle
{
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _failures = new(StringComparer.Ordinal);
    private readonly int _maxFailures;
    private readonly TimeSpan _window;

    public LoginThrottle(int maxFailures = 10, TimeSpan? window = null)
    {
        _maxFailures = maxFailures;
        _window = window ?? TimeSpan.FromMinutes(1);
    }

    public bool IsLocked(string client)
    {
        var failures = _failures.GetOrAdd(client, _ => new List<DateTimeOffset>());
        lock (failures)
        {
            failures.RemoveAll(time => time < DateTimeOffset.UtcNow - _window);
            return failures.Count >= _maxFailures;
        }
    }

    public void RecordFailure(string client)
    {
        var failures = _failures.GetOrAdd(client, _ => new List<DateTimeOffset>());
        lock (failures)
        {
            failures.Add(DateTimeOffset.UtcNow);
        }
    }

    public void Reset(string client) => _failures.TryRemove(client, out _);
}
