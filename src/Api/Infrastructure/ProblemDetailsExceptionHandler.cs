using System.Text.Json;
using Ims.Shared.Errors;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Ims.Api.Infrastructure;

public static class ProblemResponse
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync(HttpContext context, ProblemDetails problem, CancellationToken cancellationToken = default)
    {
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/problem+json; charset=utf-8";
        await JsonSerializer.SerializeAsync(context.Response.Body, problem, JsonOptions, cancellationToken);
    }

    public static ProblemDetails Create(HttpContext context, int status, string code, string detail, object? details = null, string? title = null)
    {
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title ?? ReasonPhrases.GetReasonPhrase(status),
            Detail = detail,
            Instance = context.Request.Path
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = context.TraceIdentifier;
        if (details is not null) problem.Extensions["details"] = details;
        return problem;
    }
}

public sealed class ProblemDetailsExceptionHandler : IExceptionHandler
{
    private readonly ILogger<ProblemDetailsExceptionHandler> _logger;

    public ProblemDetailsExceptionHandler(ILogger<ProblemDetailsExceptionHandler> logger) => _logger = logger;

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (context.Response.HasStarted) return false;
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
            return false;

        ProblemDetails problem;
        switch (exception)
        {
            case DomainException domain:
                problem = ProblemResponse.Create(context, domain.StatusCode, domain.Code, domain.Message,
                    domain.Details, TitleForDomain(domain));
                break;
            case DbUpdateException dbUpdate:
                _logger.LogWarning(dbUpdate, "Database update conflict for {Path}.", context.Request.Path);
                problem = ProblemResponse.Create(context, StatusCodes.Status409Conflict, ErrorCodes.Conflict,
                    "The request conflicts with existing data or violates a data integrity rule.");
                break;
            case BadHttpRequestException badRequest:
                problem = ProblemResponse.Create(context, StatusCodes.Status400BadRequest, ErrorCodes.ValidationFailed,
                    badRequest.Message);
                break;
            default:
                _logger.LogError(exception, "Unhandled exception for {Path}.", context.Request.Path);
                problem = ProblemResponse.Create(context, StatusCodes.Status500InternalServerError, "internal_error",
                    "An unexpected error occurred.");
                break;
        }
        await ProblemResponse.WriteAsync(context, problem, cancellationToken);
        return true;
    }

    private static string? TitleForDomain(DomainException domain) => domain.StatusCode switch
    {
        400 => "Validation failed",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not found",
        409 => "Conflict",
        422 => "Business rule failed",
        429 => "Too many requests",
        _ => null
    };
}
