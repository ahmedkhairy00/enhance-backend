using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Enhance.Api.Features.Auth;

public sealed class TokenService
{
    /// <summary>
    /// The workspace the token was signed for. A request is only answered for that workspace: the header a
    /// caller sends cannot move a signed in person into someone else's data.
    /// </summary>
    public const string TenantClaim = "tenant";

    private readonly JwtOptions _options;

    public TokenService(IOptions<JwtOptions> options) => _options = options.Value;

    public (string Token, DateTimeOffset ExpiresAt) Create(AppUser user, IEnumerable<string> roles)
    {
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(_options.ExpiryMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new(ClaimTypes.Name, user.FullName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(TenantClaim, user.TenantId.ToString())
        };
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.Key)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }

    /// <summary>
    /// An owner's token. It carries no workspace, on purpose: an owner works with several companies and belongs to none
    /// of them, so the claim that identifies him is the owner one and nothing here may be mistaken for a workspace
    /// binding. A request carrying this token is refused by the workspace door and answered only by the owner routes.
    /// </summary>
    public (string Token, DateTimeOffset ExpiresAt) CreateOwner(OwnerAccount owner)
    {
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(_options.ExpiryMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, owner.Id.ToString()),
            new(ClaimTypes.NameIdentifier, owner.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, owner.Email),
            new(ClaimTypes.Name, owner.FullName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(OwnerClaims.OwnerClaim, owner.Id.ToString())
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.Key)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}
