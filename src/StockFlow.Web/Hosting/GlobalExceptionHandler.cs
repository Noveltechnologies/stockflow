using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Web.Hosting;

/// <summary>
/// Maps exceptions from /api requests to the error envelope (05-api.md) with no stack traces or SQL.
/// Non-API requests fall through to the /error page.
/// </summary>
public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        // UseExceptionHandler("/error") rewrites Request.Path before handlers run: use the original path.
        var path = httpContext.Features.Get<IExceptionHandlerPathFeature>()?.Path ?? httpContext.Request.Path.Value;
        if (path is null || !new PathString(path).StartsWithSegments("/api")) return false;

        var traceId = httpContext.TraceIdentifier;
        var (status, body) = Map(exception, traceId);

        if (status >= 500)
            logger.LogError(exception, "Unhandled exception for {Method} {Path} (trace {TraceId})", httpContext.Request.Method, httpContext.Request.Path, traceId);
        else
            logger.LogInformation("Request {Method} {Path} rejected with {Status} {Code}", httpContext.Request.Method, httpContext.Request.Path, status, body.Errors[0].Code);

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(body, cancellationToken);
        return true;
    }

    public static (int Status, ApiErrorResponse Body) Map(Exception exception, string? traceId) => exception switch
    {
        DomainException de => (ErrorCodes.HttpStatusFor(de.Code), ApiErrorResponse.From(de.Code, de.Message, de.Errors, traceId)),
        DbUpdateConcurrencyException => (409, ApiErrorResponse.From(ErrorCodes.VersionConflict,
            "Someone else changed this record. Reload to see the latest version.", null, traceId)),
        BadHttpRequestException bad => (400, ApiErrorResponse.From(ErrorCodes.ValidationFailed, "The request is not valid.",
            [new FieldError(ErrorCodes.ValidationFailed, null, bad.Message)], traceId)),
        _ => (500, ApiErrorResponse.From(ErrorCodes.ServerError,
            $"Something went wrong. Try again; if it keeps happening, quote reference {traceId}.", null, traceId)),
    };
}
