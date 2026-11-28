using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using DsRail.Application.Common.Exceptions;
using DsRail.Application.Contracts.Auth;
using DsRail.Application.Features.Auth;
using MediatR;

namespace DsRail.Api.Endpoints;

public static class AuthEndpoints
{
    public sealed record RegisterRequest(string Email, string DisplayName, string Password);
    public sealed record LoginRequest(string Email, string Password);
    public sealed record RefreshRequest(string RefreshToken);
    public sealed record LogoutRequest(string RefreshToken);

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/auth")
            .WithTags("Authentication");

        group.MapPost("/register", async (RegisterRequest request, ISender sender, CancellationToken ct) =>
            {
                AuthResponseDto result = await sender.Send(
                    new RegisterUserCommand(request.Email, request.DisplayName, request.Password),
                    ct);
                return Results.Created("/api/auth/me", result);
            })
            .WithName("RegisterUser")
            .WithSummary("Registers a new operator account and issues JWT access & refresh tokens.")
            .Produces<AuthResponseDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/login", async (LoginRequest request, ISender sender, CancellationToken ct) =>
            {
                AuthResponseDto result = await sender.Send(
                    new LoginUserCommand(request.Email, request.Password),
                    ct);
                return Results.Ok(result);
            })
            .WithName("LoginUser")
            .WithSummary("Authenticates a user and issues JWT access & refresh tokens.")
            .Produces<AuthResponseDto>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/refresh", async (RefreshRequest request, ISender sender, CancellationToken ct) =>
            {
                AuthResponseDto result = await sender.Send(new RefreshTokenCommand(request.RefreshToken), ct);
                return Results.Ok(result);
            })
            .WithName("RefreshToken")
            .WithSummary("Rotates a valid refresh token and issues a fresh access/refresh token pair.")
            .Produces<AuthResponseDto>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/logout", async (LogoutRequest request, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new LogoutUserCommand(request.RefreshToken), ct);
                return Results.NoContent();
            })
            .WithName("LogoutUser")
            .WithSummary("Revokes the supplied refresh token.")
            .Produces(StatusCodes.Status204NoContent);

        group.MapGet("/me", async (ClaimsPrincipal principal, ISender sender, CancellationToken ct) =>
            {
                string? sub = principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
                    ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);

                if (!Guid.TryParse(sub, out Guid userId))
                {
                    throw new UnauthorizedException("Missing or invalid subject claim.");
                }

                UserProfileDto profile = await sender.Send(new GetCurrentUserQuery(userId), ct);
                return Results.Ok(profile);
            })
            .RequireAuthorization()
            .WithName("GetCurrentUser")
            .WithSummary("Returns the authenticated user profile.")
            .Produces<UserProfileDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }
}
