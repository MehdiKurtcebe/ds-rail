using DsRail.Application.Abstractions;
using DsRail.Application.Common.Exceptions;
using DsRail.Application.Common.Mapping;
using DsRail.Application.Contracts.Auth;
using DsRail.Domain.Entities;
using FluentValidation;
using MediatR;

namespace DsRail.Application.Features.Auth;

public sealed record RegisterUserCommand(string Email, string DisplayName, string Password) : IRequest<AuthResponseDto>;

public sealed class RegisterUserCommandValidator : AbstractValidator<RegisterUserCommand>
{
    public RegisterUserCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.DisplayName).NotEmpty().MinimumLength(2).MaximumLength(128);
        RuleFor(x => x.Password)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(128)
            .Matches(@"[A-Za-z]").WithMessage("Password must contain at least one letter.")
            .Matches(@"\d").WithMessage("Password must contain at least one digit.");
    }
}

public sealed class RegisterUserCommandHandler(
    IUserAuthStore authStore,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    ISystemClock clock)
    : IRequestHandler<RegisterUserCommand, AuthResponseDto>
{
    public async Task<AuthResponseDto> Handle(RegisterUserCommand request, CancellationToken cancellationToken)
    {
        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        if (await authStore.EmailExistsAsync(normalizedEmail, cancellationToken))
        {
            throw new ConflictException($"An account with email '{normalizedEmail}' already exists.");
        }

        DateTime now = clock.UtcNow;
        string hash = passwordHasher.HashPassword(request.Password);
        User user = new(Guid.NewGuid(), normalizedEmail, request.DisplayName.Trim(), hash, now);

        IssuedAccessToken access = tokenService.CreateAccessToken(user, now);
        IssuedRefreshToken refresh = tokenService.CreateRefreshToken(now);
        RefreshToken refreshEntity = new(Guid.NewGuid(), user.Id, refresh.TokenHash, now, refresh.ExpiresAtUtc);

        await authStore.AddUserAsync(user, cancellationToken);
        await authStore.AddRefreshTokenAsync(refreshEntity, cancellationToken);
        await authStore.SaveChangesAsync(cancellationToken);

        return new AuthResponseDto(
            AccessToken: access.Token,
            AccessTokenExpiresAtUtc: access.ExpiresAtUtc,
            RefreshToken: refresh.PlainToken,
            RefreshTokenExpiresAtUtc: refresh.ExpiresAtUtc,
            User: user.ToProfileDto());
    }
}

public sealed record LoginUserCommand(string Email, string Password) : IRequest<AuthResponseDto>;

public sealed class LoginUserCommandValidator : AbstractValidator<LoginUserCommand>
{
    public LoginUserCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Password).NotEmpty();
    }
}

public sealed class LoginUserCommandHandler(
    IUserAuthStore authStore,
    IPasswordHasher passwordHasher,
    ITokenService tokenService,
    ISystemClock clock)
    : IRequestHandler<LoginUserCommand, AuthResponseDto>
{
    public async Task<AuthResponseDto> Handle(LoginUserCommand request, CancellationToken cancellationToken)
    {
        string normalizedEmail = request.Email.Trim().ToLowerInvariant();
        User? user = await authStore.FindByEmailAsync(normalizedEmail, cancellationToken);

        if (user is null || !passwordHasher.VerifyPassword(request.Password, user.PasswordHash))
        {
            throw new UnauthorizedException("Invalid email or password.");
        }

        DateTime now = clock.UtcNow;
        IssuedAccessToken access = tokenService.CreateAccessToken(user, now);
        IssuedRefreshToken refresh = tokenService.CreateRefreshToken(now);
        RefreshToken refreshEntity = new(Guid.NewGuid(), user.Id, refresh.TokenHash, now, refresh.ExpiresAtUtc);

        await authStore.AddRefreshTokenAsync(refreshEntity, cancellationToken);
        await authStore.SaveChangesAsync(cancellationToken);

        return new AuthResponseDto(
            AccessToken: access.Token,
            AccessTokenExpiresAtUtc: access.ExpiresAtUtc,
            RefreshToken: refresh.PlainToken,
            RefreshTokenExpiresAtUtc: refresh.ExpiresAtUtc,
            User: user.ToProfileDto());
    }
}

public sealed record RefreshTokenCommand(string RefreshToken) : IRequest<AuthResponseDto>;

public sealed class RefreshTokenCommandValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenCommandValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty();
    }
}

public sealed class RefreshTokenCommandHandler(
    IUserAuthStore authStore,
    ITokenService tokenService,
    ISystemClock clock)
    : IRequestHandler<RefreshTokenCommand, AuthResponseDto>
{
    public async Task<AuthResponseDto> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        DateTime now = clock.UtcNow;
        string tokenHash = tokenService.HashRefreshToken(request.RefreshToken);
        RefreshToken? existing = await authStore.FindRefreshTokenByHashAsync(tokenHash, cancellationToken);

        if (existing is null)
        {
            throw new UnauthorizedException("Invalid refresh token.");
        }

        // Reuse detection: if an already-revoked refresh token is presented again, revoke all user sessions
        if (existing.IsRevoked)
        {
            await authStore.RevokeAllUserRefreshTokensAsync(existing.UserId, now, cancellationToken);
            await authStore.SaveChangesAsync(cancellationToken);
            throw new UnauthorizedException("Refresh token has already been revoked.");
        }

        if (existing.IsExpired(now))
        {
            throw new UnauthorizedException("Refresh token has expired.");
        }

        User? user = await authStore.FindByIdAsync(existing.UserId, cancellationToken);
        if (user is null)
        {
            throw new UnauthorizedException("User account no longer exists.");
        }

        IssuedAccessToken access = tokenService.CreateAccessToken(user, now);
        IssuedRefreshToken nextRefresh = tokenService.CreateRefreshToken(now);

        existing.Revoke(now, replacedByTokenHash: nextRefresh.TokenHash);
        RefreshToken nextEntity = new(Guid.NewGuid(), user.Id, nextRefresh.TokenHash, now, nextRefresh.ExpiresAtUtc);

        await authStore.AddRefreshTokenAsync(nextEntity, cancellationToken);
        await authStore.SaveChangesAsync(cancellationToken);

        return new AuthResponseDto(
            AccessToken: access.Token,
            AccessTokenExpiresAtUtc: access.ExpiresAtUtc,
            RefreshToken: nextRefresh.PlainToken,
            RefreshTokenExpiresAtUtc: nextRefresh.ExpiresAtUtc,
            User: user.ToProfileDto());
    }
}

public sealed record LogoutUserCommand(string RefreshToken) : IRequest<Unit>;

public sealed class LogoutUserCommandValidator : AbstractValidator<LogoutUserCommand>
{
    public LogoutUserCommandValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty();
    }
}

public sealed class LogoutUserCommandHandler(
    IUserAuthStore authStore,
    ITokenService tokenService,
    ISystemClock clock)
    : IRequestHandler<LogoutUserCommand, Unit>
{
    public async Task<Unit> Handle(LogoutUserCommand request, CancellationToken cancellationToken)
    {
        string tokenHash = tokenService.HashRefreshToken(request.RefreshToken);
        RefreshToken? existing = await authStore.FindRefreshTokenByHashAsync(tokenHash, cancellationToken);

        if (existing is not null && !existing.IsRevoked)
        {
            existing.Revoke(clock.UtcNow);
            await authStore.SaveChangesAsync(cancellationToken);
        }

        return Unit.Value;
    }
}

public sealed record GetCurrentUserQuery(Guid UserId) : IRequest<UserProfileDto>;

public sealed class GetCurrentUserQueryHandler(IUserAuthStore authStore)
    : IRequestHandler<GetCurrentUserQuery, UserProfileDto>
{
    public async Task<UserProfileDto> Handle(GetCurrentUserQuery request, CancellationToken cancellationToken)
    {
        User? user = await authStore.FindByIdAsync(request.UserId, cancellationToken);
        return user?.ToProfileDto() ?? throw new NotFoundException("User not found.");
    }
}
