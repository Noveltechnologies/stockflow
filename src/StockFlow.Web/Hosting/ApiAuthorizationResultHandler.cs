using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Web.Hosting;

/// <summary>
/// For /api requests a failed authorization always answers with the error envelope (401 unauthenticated or
/// 403 forbidden) instead of a redirect, whatever authentication scheme was used. Pages keep the default
/// behaviour (redirect to /sign-in or /access-denied).
/// </summary>
public sealed class ApiAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        // SEC-03: a System Administrator without MFA is sent to the MFA setup (pages) or told to set it up (API).
        var mfaRequired = authorizeResult.Forbidden && authorizeResult.AuthorizationFailure?.FailureReasons
            .Any(r => r.Message == MfaPolicy.FailureReason) == true;
        if (mfaRequired && !context.Request.Path.StartsWithSegments("/api"))
        {
            var returnUrl = context.Request.Path + context.Request.QueryString;
            context.Response.Redirect($"{MfaPolicy.SetupPath}?returnUrl={Uri.EscapeDataString(returnUrl)}");
            return;
        }
        if (mfaRequired)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(ApiErrorResponse.From(ErrorCodes.Forbidden, MfaPolicy.RequiredMessage, null, context.TraceIdentifier));
            return;
        }

        if (!context.Request.Path.StartsWithSegments("/api") || authorizeResult.Succeeded)
        {
            await _default.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        var (status, code, message) = authorizeResult.Forbidden
            ? (StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "You don't have permission to do this.")
            : (StatusCodes.Status401Unauthorized, ErrorCodes.Unauthenticated, "Sign in to continue.");
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(ApiErrorResponse.From(code, message, null, context.TraceIdentifier));
    }
}
