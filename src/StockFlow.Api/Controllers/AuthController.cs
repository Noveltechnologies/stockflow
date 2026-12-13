using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Api.Controllers;

/// <summary>Authentication endpoints (same cookie session as the web app). MFA and password reset are added by the account module.</summary>
[Route(RoutePrefix + "auth")]
public sealed class AuthController(ISignInService signIn, IProfileService profile) : ApiControllerBase
{
    public const string SignInRateLimitPolicy = "sign-in";

    public sealed record SignInResponse(bool SignedIn);

    public sealed record SignInRequest([Required, EmailAddress] string Email, [Required] string Password, bool RememberMe = false);

    /// <summary>Signs in and sets the auth cookie. One generic message for any wrong email or password.</summary>
    [HttpPost("sign-in")]
    [AllowAnonymous]
    [ProducesResponseType<ApiResponse<SignInResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SignIn(SignInRequest request, CancellationToken cancellationToken)
    {
        var result = await signIn.PasswordSignInAsync(request.Email, request.Password, request.RememberMe, cancellationToken);
        if (!result.Succeeded)
        {
            var message = result.Outcome == SignInOutcome.RequiresTwoFactor ? "A verification code is required." : result.Message ?? ISignInService.WrongCredentialsMessage;
            return Unauthorized(ApiErrorResponse.From(ErrorCodes.Unauthenticated, message, null, HttpContext.TraceIdentifier));
        }
        return OkEnvelope(new SignInResponse(true), "Signed in");
    }

    [HttpPost("sign-out")]
    public async Task<IActionResult> SignOutUser(CancellationToken cancellationToken)
    {
        await signIn.SignOutAsync(cancellationToken);
        return OkEnvelope(new { signedOut = true }, "Signed out");
    }

    /// <summary>Profile, roles, permissions and warehouses of the signed-in user (UI-R4).</summary>
    [HttpGet("me")]
    [ProducesResponseType<ApiResponse<MeDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken) => OkEnvelope(await profile.GetMeAsync(cancellationToken));
}
