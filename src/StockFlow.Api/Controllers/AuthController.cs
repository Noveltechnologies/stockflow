using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Api.Controllers;

/// <summary>Authentication and the user's own account (same cookie session as the web app; S-01..S-05, SEC-01..05).</summary>
[Route(RoutePrefix + "auth")]
public sealed class AuthController(ISignInService signIn, IProfileService profile, IAccountService account, ICurrentUser currentUser) : ApiControllerBase
{
    public const string SignInRateLimitPolicy = "sign-in";

    /// <param name="RequiresMfa">Password accepted; send the authenticator code (or a recovery code) to POST /auth/mfa/verify.</param>
    /// <param name="MfaSetupRequired">Signed in, but MFA must be set up (POST /auth/mfa/setup, then /auth/mfa/verify) before anything else.</param>
    public sealed record SignInResponse(bool SignedIn, bool RequiresMfa = false, bool MfaSetupRequired = false);

    public sealed record SignInRequest([Required, EmailAddress] string Email, [Required] string Password, bool RememberMe = false);

    /// <summary>Signs in and sets the auth cookie. One generic message for any wrong email or password.</summary>
    [HttpPost("sign-in")]
    [AllowAnonymous]
    [ProducesResponseType<ApiResponse<SignInResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> SignIn(SignInRequest request, CancellationToken cancellationToken)
    {
        var result = await signIn.PasswordSignInAsync(request.Email, request.Password, request.RememberMe, cancellationToken);
        if (result.Outcome == SignInOutcome.RequiresTwoFactor)
            return OkEnvelope(new SignInResponse(false, RequiresMfa: true), "Enter the 6-digit code from your authenticator app.");
        if (!result.Succeeded)
            return Unauthorized(ApiErrorResponse.From(ErrorCodes.Unauthenticated, result.Message ?? ISignInService.WrongCredentialsMessage, null, HttpContext.TraceIdentifier));
        return OkEnvelope(new SignInResponse(true, MfaSetupRequired: result.MfaSetupRequired),
            result.MfaSetupRequired ? MfaPolicy.RequiredMessage : "Signed in");
    }

    [HttpPost("sign-out")]
    [AllowWithoutMfa]
    public async Task<IActionResult> SignOutUser(CancellationToken cancellationToken)
    {
        await signIn.SignOutAsync(cancellationToken);
        return OkEnvelope(new { signedOut = true }, "Signed out");
    }

    /// <summary>Profile, roles, permissions and warehouses of the signed-in user (UI-R4).</summary>
    [HttpGet("me")]
    [AllowWithoutMfa]
    [ProducesResponseType<ApiResponse<MeDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken) => OkEnvelope(await profile.GetMeAsync(cancellationToken));

    /// <summary>S-02: always the same answer, whether or not the account exists.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        await account.RequestPasswordResetAsync(request, cancellationToken);
        return OkEnvelope(new { sent = true }, IAccountService.ForgotPasswordMessage);
    }

    /// <summary>S-03: token from the emailed link (valid 1 hour, works once).</summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        await account.ResetPasswordAsync(request, cancellationToken);
        return OkEnvelope(new { reset = true }, "Your password has been changed. Sign in with the new password.");
    }

    /// <summary>S-05: change own password; other sessions end, this one is renewed.</summary>
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        await account.ChangePasswordAsync(request, cancellationToken);
        await signIn.RefreshSignInAsync(cancellationToken);
        return OkEnvelope(new { changed = true }, "Password changed");
    }

    /// <summary>S-04: authenticator key, otpauth URI and QR code (SVG) for setting up MFA.</summary>
    [HttpPost("mfa/setup")]
    [AllowWithoutMfa]
    [ProducesResponseType<ApiResponse<MfaSetupDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MfaSetup(CancellationToken cancellationToken)
    {
        var setup = await account.GetMfaSetupAsync(cancellationToken);
        if (setup.SecurityStampChanged) await signIn.RefreshSignInAsync(cancellationToken);
        return OkEnvelope(setup);
    }

    /// <summary>
    /// Signed in: confirms MFA setup with a 6-digit code and returns 10 recovery codes (shown once).
    /// Not signed in (after sign-in answered requiresMfa): completes sign-in with a code or a recovery code.
    /// </summary>
    [HttpPost("mfa/verify")]
    [AllowAnonymous]
    public async Task<IActionResult> MfaVerify(MfaVerifyRequest request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated)
        {
            var useRecovery = !string.IsNullOrWhiteSpace(request.RecoveryCode);
            var result = await signIn.TwoFactorSignInAsync(useRecovery ? request.RecoveryCode! : request.Code ?? "", useRecovery, cancellationToken);
            if (!result.Succeeded)
                return Unauthorized(ApiErrorResponse.From(ErrorCodes.Unauthenticated, result.Message ?? ISignInService.WrongCodeMessage, null, HttpContext.TraceIdentifier));
            return OkEnvelope(new SignInResponse(true), "Signed in");
        }
        var codes = await account.VerifyMfaSetupAsync(request.Code ?? "", cancellationToken);
        await signIn.RefreshSignInAsync(cancellationToken);
        return OkEnvelope(codes, "Two-step verification is on. Save your recovery codes now; they are shown only once.");
    }
}
