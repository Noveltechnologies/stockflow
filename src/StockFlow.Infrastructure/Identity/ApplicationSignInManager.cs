using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockFlow.Application.Identity;

namespace StockFlow.Infrastructure.Identity;

/// <summary>
/// SignInManager that (1) refuses inactive users (generic error, S-01), (2) invalidates sessions of users that
/// were deactivated (security stamp validation every 5 min, SEC-05) and (3) adds an auth-time claim used for the
/// 12-hour absolute session limit.
/// </summary>
public sealed class ApplicationSignInManager(
    UserManager<ApplicationUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<ApplicationUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<ApplicationUser> confirmation)
    : SignInManager<ApplicationUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public const string AuthTimeClaim = "sf:auth_time";
    public static readonly TimeSpan AbsoluteSessionLifetime = TimeSpan.FromHours(12);

    public override async Task<bool> CanSignInAsync(ApplicationUser user) => user.IsActive && await base.CanSignInAsync(user);

    public override async Task<ApplicationUser?> ValidateSecurityStampAsync(ClaimsPrincipal? principal)
    {
        var user = await base.ValidateSecurityStampAsync(principal);
        return user is { IsActive: true } ? user : null;
    }

    public override Task SignInWithClaimsAsync(ApplicationUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        var claims = additionalClaims.Where(c => c.Type != AuthTimeClaim).ToList();
        claims.Add(new Claim(AuthTimeClaim, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64));
        return base.SignInWithClaimsAsync(user, authenticationProperties, claims);
    }

    /// <summary>True when the principal's session is older than 12 hours (SEC-05 absolute limit).</summary>
    public static bool IsPastAbsoluteLifetime(ClaimsPrincipal? principal, DateTimeOffset now)
    {
        var value = principal?.FindFirst(AuthTimeClaim)?.Value;
        if (value is null || !long.TryParse(value, out var seconds)) return false;
        return now - DateTimeOffset.FromUnixTimeSeconds(seconds) > AbsoluteSessionLifetime;
    }
}
