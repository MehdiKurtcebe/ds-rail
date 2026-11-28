namespace DsRail.Infrastructure.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "DsRail.Api";
    public string Audience { get; set; } = "DsRail.Web";
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;
}

public sealed class SeedDemoUserOptions
{
    public const string SectionName = "Auth:SeedDemoUser";

    public string? Email { get; set; }
    public string? DisplayName { get; set; }
    public string? Password { get; set; }
}
