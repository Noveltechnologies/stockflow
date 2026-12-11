using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Api.Middleware;

/// <summary>
/// Central exception → HTTP mapping (master doc §14). Unexpected errors are logged with a trace id
/// and returned without internal details, so stack traces never leak to clients.
/// </summary>
public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, body) = exception switch
        {
            ValidationException ve => (StatusCodes.Status400BadRequest, ApiResponse.Fail(ve.Message, ve.Errors)),
            NotFoundException nf => (StatusCodes.Status404NotFound, ApiResponse.Fail(nf.Message)),
            ConflictException ce => (StatusCodes.Status409Conflict, ApiResponse.Fail(ce.Message)),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict,
                ApiResponse.Fail("The record was changed by another user. Reload and try again.")),
            DomainException de => (StatusCodes.Status422UnprocessableEntity, ApiResponse.Fail(de.Message)),
            _ => (StatusCodes.Status500InternalServerError,
                ApiResponse.Fail($"An unexpected error occurred. Trace id: {httpContext.TraceIdentifier}")),
        };

        if (status >= 500)
            logger.LogError(exception, "Unhandled exception for {Method} {Path} (trace {TraceId})",
                httpContext.Request.Method, httpContext.Request.Path, httpContext.TraceIdentifier);
        else
            logger.LogInformation("Request {Method} {Path} rejected with {Status}: {Message}",
                httpContext.Request.Method, httpContext.Request.Path, status, exception.Message);

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(body, cancellationToken);
        return true;
    }
}
