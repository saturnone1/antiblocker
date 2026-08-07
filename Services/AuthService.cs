using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace antiblocker.Services;

public class AuthService
{
    private readonly string? _password;
    private readonly ILogger<AuthService> _logger;
    private readonly ConcurrentDictionary<string, DateTime> _sessions = new();

    public AuthService(IConfiguration configuration, ILogger<AuthService> logger)
    {
        _logger = logger;

        // 기본값을 두지 않는다. 설정되지 않았으면 로그인을 전부 거부한다(fail closed).
        // 예전에는 appsettings.json 에 비밀번호가 들어 있었고 저장소가 공개라 그대로 노출됐다.
        var configured = configuration["AppPassword"];
        _password = string.IsNullOrWhiteSpace(configured) ? null : configured;

        if (_password is null)
            _logger.LogError("AppPassword is not configured. All logins will be rejected.");
    }

    public bool ValidatePassword(string password)
    {
        if (_password is null) return false;

        // 앞자리부터 맞춰가는 timing attack 을 막기 위해 고정 시간 비교
        // (길이가 다르면 즉시 false. 길이는 어차피 숨겨지지 않는다.)
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(password),
            Encoding.UTF8.GetBytes(_password));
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
