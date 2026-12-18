using System.Diagnostics;
using System.Text.RegularExpressions;
using Serilog.Context;

namespace Ims.Api.Infrastructure;

/// <summary>
/// Assigns every request a correlation id (from <c>X-Correlation-ID</c> when it is valid, otherwise
/// from the current activity/request trace), exposes it on the response and pushes it into the
/// Serilog log context so every structured log entry emitted while handling the request carries it.
/// </summary>
public sealed class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-ID";
    public const string LogPropertyName = "CorrelationId";
    private const int MaxLength = 128;

    private static readonly Regex ValidValue = new("^[A-Za-z0-9._:-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[HeaderName].ToString();
        var correlationId = !string.IsNullOrWhiteSpace(incoming)
                            && incoming.Length <= MaxLength
                            && ValidValue.IsMatch(incoming)
            ? incoming
            : Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

        if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Length > MaxLength)
            correlationId = Guid.NewGuid().ToString("N");

        context.TraceIdentifier = correlationId;
        context.Items[LogPropertyName] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty(LogPropertyName, correlationId))
        {
            await _next(context);
        }
    }
}
