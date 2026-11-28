using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DsRail.Application.Abstractions;
using DsRail.Domain.Entities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DsRail.Infrastructure.Auth;

public sealed class JwtTokenService(IOptions<JwtOptions> optionsAccessor) : ITokenService
{
    private readonly JwtOptions _options = optionsAccessor.Value;

    public IssuedAccessToken CreateAccessToken(User user, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(user);
        EnsureValidSigningKey();

        DateTime issuedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        DateTime expiresAt = issuedAt.AddMinutes(Math.Clamp(_options.AccessTokenMinutes, 1, 1440));

        SymmetricSecurityKey key = new(Encoding.UTF8.GetBytes(_options.SigningKey));
        SigningCredentials credentials = new(key, SecurityAlgorithms.HmacSha256);

        Claim[] claims =
        [
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Name, user.DisplayName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(JwtRegisteredClaimNames.Iat, new DateTimeOffset(issuedAt).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
        ];

        JwtSecurityToken token = new(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: issuedAt,
            expires: expiresAt,
            signingCredentials: credentials);

        string serialized = new JwtSecurityTokenHandler().WriteToken(token);
        return new IssuedAccessToken(serialized, expiresAt);
    }

    public IssuedRefreshToken CreateRefreshToken(DateTime utcNow)
    {
        DateTime issuedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        DateTime expiresAt = issuedAt.AddDays(Math.Clamp(_options.RefreshTokenDays, 1, 90));

        byte[] randomBytes = RandomNumberGenerator.GetBytes(32);
        string plainToken = Base64UrlEncoder.Encode(randomBytes);
        string tokenHash = HashRefreshToken(plainToken);

        return new IssuedRefreshToken(plainToken, tokenHash, expiresAt);
    }

    public string HashRefreshToken(string plainToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plainToken);
        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(plainToken));
        return Convert.ToHexStringLower(hashBytes);
    }

    private void EnsureValidSigningKey()
    {
        if (string.IsNullOrWhiteSpace(_options.SigningKey) || Encoding.UTF8.GetByteCount(_options.SigningKey) < 32)
        {
            throw new InvalidOperationException("Jwt:SigningKey must be configured and at least 32 bytes long.");
        }
    }
}
