using System.Collections.Concurrent;

namespace antiblocker.Services;

public class AuthService
{
    private readonly string _password;
    private readonly ConcurrentDictionary<string, DateTime> _sessions = new();

    public AuthService(IConfiguration configuration)
    {
        _password = configuration["AppPassword"] ?? "changeme123";
    }

    public bool ValidatePassword(string password)
    {
        return password == _password;
    }

    public string CreateSession()
    {
        var token = Guid.NewGuid().ToString();
        _sessions[token] = DateTime.UtcNow;
        CleanExpiredSessions();
        return token;
    }

    public bool IsValidSession(string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        if (!_sessions.TryGetValue(token, out var created)) return false;

        // 24시간 후 만료
        if (DateTime.UtcNow - created > TimeSpan.FromHours(24))
        {
            _sessions.TryRemove(token, out _);
            return false;
        }

        return true;
    }

    private void CleanExpiredSessions()
    {
        var expiry = DateTime.UtcNow.AddHours(-24);
        foreach (var kvp in _sessions)
        {
            if (kvp.Value < expiry)
                _sessions.TryRemove(kvp.Key, out _);
        }
    }
}
