namespace DsRail.Application.Contracts.Auth;

public sealed record UserProfileDto(
    Guid Id,
    string Email,
    string DisplayName,
    DateTime CreatedAtUtc);

public sealed record AuthResponseDto(
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc,
    UserProfileDto User);
