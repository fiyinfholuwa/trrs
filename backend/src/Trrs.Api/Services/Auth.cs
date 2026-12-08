using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Trrs.Api.Services;

/// <summary>PBKDF2-SHA256 password hashing: "pbkdf2$iterations$salt$hash".</summary>
public static class PasswordHasher
{
    private const int Iterations = 100_000;
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
    public static bool Verify(string password, string stored)
    {
        var p = stored.Split('$');
        if (p.Length != 4 || p[0] != "pbkdf2") return false;
        var salt = Convert.FromBase64String(p[2]); var want = Convert.FromBase64String(p[3]);
        var got = Rfc2898DeriveBytes.Pbkdf2(password, salt, int.Parse(p[1]), HashAlgorithmName.SHA256, want.Length);
        return CryptographicOperations.FixedTimeEquals(got, want);
    }
}

public sealed record TokenPayload(int Sub, string Username, string Name, string Role, long Exp);

/// <summary>Compact signed bearer token: base64url(payload).base64url(HMAC-SHA256(payload)).</summary>
public sealed class TokenService
{
    private readonly byte[] _key;
    public TimeSpan Lifetime { get; }
    public TokenService(IConfiguration cfg, ILogger<TokenService> log)
    {
        var secret = cfg["Trrs:TokenSecret"];
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32 || secret.StartsWith("replace-this", StringComparison.OrdinalIgnoreCase))
        {
            log.LogWarning("Trrs:TokenSecret is missing, still the placeholder, or shorter than 32 characters; using a random key. Sign-ins will not survive a restart.");
            _key = RandomNumberGenerator.GetBytes(32);
        }
        else _key = Encoding.UTF8.GetBytes(secret);
        Lifetime = TimeSpan.FromHours(double.TryParse(cfg["Trrs:TokenHours"], out var h) ? h : 8);
    }

    public string Issue(int id, string username, string name, string role)
    {
        var payload = new TokenPayload(id, username, name, role, DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds());
        var body = B64(JsonSerializer.SerializeToUtf8Bytes(payload));
        return body + "." + B64(HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(body)));
    }

    public TokenPayload? Validate(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        var expected = HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(parts[0]));
        byte[] sig;
        try { sig = UnB64(parts[1]); } catch { return null; }
        if (!CryptographicOperations.FixedTimeEquals(expected, sig)) return null;
        var p = JsonSerializer.Deserialize<TokenPayload>(UnB64(parts[0]));
        return p is null || p.Exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? null : p;
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] UnB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

public sealed class TokenAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string Scheme = "Bearer";
    private readonly TokenService _tokens;
    public TokenAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e, TokenService tokens)
        : base(o, l, e) => _tokens = tokens;

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? h = Request.Headers.Authorization;
        if (h is null || !h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(AuthenticateResult.NoResult());
        var p = _tokens.Validate(h[7..].Trim());
        if (p is null) return Task.FromResult(AuthenticateResult.Fail("Invalid or expired token"));
        var id = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, p.Sub.ToString()), new Claim(ClaimTypes.Name, p.Username),
            new Claim("full_name", p.Name), new Claim(ClaimTypes.Role, p.Role)
        }, Scheme);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(id), Scheme)));
    }
}

public static class Roles
{
    public const string Admin = "admin", Analyst = "analyst", Viewer = "viewer";
    public const string CanRun = "CanRun", CanAdmin = "CanAdmin";
    public static string User(this ClaimsPrincipal p) => p.Identity?.Name ?? "anonymous";
}
