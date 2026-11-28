namespace DsRail.Domain.Entities;

public sealed class RefreshToken
{
    private RefreshToken()
    {
    }

    public RefreshToken(
        Guid id,
        Guid userId,
        string tokenHash,
        DateTime createdAtUtc,
        DateTime expiresAtUtc)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("RefreshToken Id must not be empty.", nameof(id));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("UserId must not be empty.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(tokenHash))
        {
            throw new ArgumentException("TokenHash is required.", nameof(tokenHash));
        }

        DateTime created = DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc);
        DateTime expires = DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc);
        if (expires <= created)
        {
            throw new ArgumentOutOfRangeException(nameof(expiresAtUtc), "ExpiresAtUtc must be after CreatedAtUtc.");
        }

        Id = id;
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAtUtc = created;
        ExpiresAtUtc = expires;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public string? ReplacedByTokenHash { get; private set; }

    public User? User { get; private set; }

    public bool IsRevoked => RevokedAtUtc.HasValue;

    public bool IsExpired(DateTime utcNow) => DateTime.SpecifyKind(utcNow, DateTimeKind.Utc) >= ExpiresAtUtc;

    public bool IsActive(DateTime utcNow) => !IsRevoked && !IsExpired(utcNow);

    public void Revoke(DateTime utcNow, string? replacedByTokenHash = null)
    {
        if (IsRevoked)
        {
            return;
        }

        RevokedAtUtc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        ReplacedByTokenHash = replacedByTokenHash;
    }
}
