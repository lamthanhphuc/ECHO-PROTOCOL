using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using Microsoft.EntityFrameworkCore;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace EchoProtocol.Api.Services;

public class JwtTokenService : IJwtTokenService
{
    public const string AccountVersionClaim = "account_version";

    // PostgreSQL timestamps have microsecond precision.
    public static string AccountVersion(DateTime updatedAt) =>
        (updatedAt.Ticks / 10).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public const string AdminFamilyClaim = "admin_family";

    public const string PlayerFamilyClaim = "player_family";

    public static string? SessionFamily(ClaimsPrincipal principal) =>
        principal.FindFirstValue(principal.IsInRole(nameof(UserRole.ADMIN)) ? AdminFamilyClaim : PlayerFamilyClaim);

    public static async Task<bool> IsSessionActiveAsync(ClaimsPrincipal? principal, AppDbContext db, CancellationToken ct)
    {
        if (!Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return false;
        var users = db.Users.AsNoTracking().Where(user => user.Id == userId && user.Status == UserStatus.ACTIVE);
        var admin = principal!.IsInRole(nameof(UserRole.ADMIN));
        var claim = SessionFamily(principal);
        // Player tokens issued before family binding remain usable until their original expiry.
        if (admin || claim != null)
        {
            if (!Guid.TryParse(claim, out var family)) return false;
            var role = admin ? UserRole.ADMIN : UserRole.PLAYER;
            var now = DateTime.UtcNow;
            users = users.Where(user => user.Role == role && db.RefreshSessions.Any(session =>
                session.UserId == user.Id && session.FamilyId == family &&
                session.RevokedAtUtc == null && session.ExpiresAtUtc > now));
        }
        var updatedAt = await users.Select(user => (DateTime?)user.UpdatedAt).SingleOrDefaultAsync(ct);
        return updatedAt.HasValue && principal.FindFirstValue(AccountVersionClaim) == AccountVersion(updatedAt.Value);
    }

    private readonly JwtSettings _settings;

    public JwtTokenService(IOptions<JwtSettings> settings)
    {
        _settings = settings.Value;
    }

    public (string AccessToken, DateTime ExpiresAtUtc) GenerateToken(User user, Guid? familyId = null)
    {
        var expiresAtUtc = DateTime.UtcNow.AddMinutes(_settings.ExpiryMinutes);
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.SecretKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(AccountVersionClaim, AccountVersion(user.UpdatedAt)),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        if (familyId.HasValue)
            claims.Add(new Claim(user.Role == UserRole.ADMIN ? AdminFamilyClaim : PlayerFamilyClaim, familyId.Value.ToString()));

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            expires: expiresAtUtc,
            signingCredentials: credentials);

        var accessToken = new JwtSecurityTokenHandler().WriteToken(token);
        return (accessToken, expiresAtUtc);
    }
}
