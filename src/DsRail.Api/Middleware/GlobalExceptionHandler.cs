using DsRail.Application.Common.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace DsRail.Api.Middleware;

/// <summary>
/// Centralized exception handler converting domain/application/validation errors into
/// consistent RFC 9457 Problem Details responses.
/// </summary>
public sealed class GlobalExceptionHandler(
    IHostEnvironment environment,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is ValidationException validationEx)
        {
            Dictionary<string, string[]> errors = validationEx.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());

            HttpValidationProblemDetails problem = new(errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Validation failed",
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                Instance = httpContext.Request.Path
            };
            problem.Extensions["traceId"] = httpContext.TraceIdentifier;

            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
            return true;
        }

        (int statusCode, string title, string type, string detail) = exception switch
        {
            NotFoundException nf => (
                StatusCodes.Status404NotFound,
                "Resource not found",
                "https://tools.ietf.org/html/rfc9110#section-15.5.5",
                nf.Message),

            ConflictException cf => (
                StatusCodes.Status409Conflict,
                "Resource conflict",
                "https://tools.ietf.org/html/rfc9110#section-15.5.10",
                cf.Message),

            UnauthorizedException or UnauthorizedAccessException => (
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "https://tools.ietf.org/html/rfc9110#section-15.5.2",
                exception.Message),

            BadHttpRequestException badReq => (
                StatusCodes.Status400BadRequest,
                "Bad request",
                "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                badReq.Message),

            _ => (
                StatusCodes.Status500InternalServerError,
                "Internal server error",
                "https://tools.ietf.org/html/rfc9110#section-15.6.1",
                environment.IsDevelopment()
                    ? exception.Message
                    : "An unexpected error occurred while processing the request.")
        };

        if (statusCode >= 500)
        {
            logger.LogError(exception, "Unhandled exception processing {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        }
        else
        {
            logger.LogWarning("Request error ({StatusCode}) on {Method} {Path}: {Message}", statusCode, httpContext.Request.Method, httpContext.Request.Path, exception.Message);
        }

        ProblemDetails problemDetails = new()
        {
            Status = statusCode,
            Title = title,
            Type = type,
            Detail = detail,
            Instance = httpContext.Request.Path
        };
        problemDetails.Extensions["traceId"] = httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = statusCode;
        await httpContext.Response.WriteAsJsonAsync(problemDetails, cancellationToken);
        return true;
    }
}
