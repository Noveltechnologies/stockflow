using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Account;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using SignInResult = StockFlow.Application.Account.SignInResult;

namespace StockFlow.Infrastructure.Identity;

/// <summary>
/// Password sign-in with lockout (5 failures / 15 min), inactive-user rejection, TOTP / recovery-code second step
/// (SEC-03, U5) and audit entries (AUD-01).
/// </summary>
public sealed class SignInService(
    ApplicationSignInManager signInManager,
    UserManager<ApplicationUser> userManager,
    IStockFlowDbContext db,
    IAuditWriter audit,
    ICurrentUser currentUser,
    IUserAccessService access,
    IDataProtectionProvider dataProtection,
    IBusinessClock clock) : ISignInService
{
    public async Task<SignInResult> PasswordSignInAsync(string email, string password, bool rememberMe = false, CancellationToken cancellationToken = default)
    {
        email = (email ?? "").Trim();
        var user = string.IsNullOrEmpty(email) ? null : await userManager.FindByEmailAsync(email);
        if (user is null || !user.IsActive)
        {
            await Failed(user?.Id, email, user is null ? "unknown user" : "inactive user", cancellationToken);
            return new SignInResult(SignInOutcome.Failed, ISignInService.WrongCredentialsMessage);
        }

        var result = await signInManager.PasswordSignInAsync(user, password ?? "", rememberMe, lockoutOnFailure: true);
        if (result.Succeeded) return await Succeeded(user, email, "signed in", cancellationToken);
        if (result.RequiresTwoFactor) return new SignInResult(SignInOutcome.RequiresTwoFactor, null);
        if (result.IsLockedOut)
        {
            await Failed(user.Id, user.UserName ?? email, "locked out", cancellationToken);
            return new SignInResult(SignInOutcome.LockedOut, ISignInService.LockedOutMessage);
        }
        await Failed(user.Id, user.UserName ?? email, "wrong password", cancellationToken);
        return new SignInResult(SignInOutcome.Failed, ISignInService.WrongCredentialsMessage);
    }

    public async Task<SignInResult> TwoFactorSignInAsync(string code, bool isRecoveryCode, CancellationToken cancellationToken = default)
    {
        var user = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null || !user.IsActive)
            return new SignInResult(SignInOutcome.Failed, ISignInService.CodeStepExpiredMessage);

        // Recovery codes are stored as "xxxxx-xxxxx": keep the dash; authenticator codes may be typed "123 456".
        var normalized = isRecoveryCode ? (code ?? "").Replace(" ", "").Trim() : (code ?? "").Replace(" ", "").Replace("-", "").Trim();
        var result = isRecoveryCode
            ? await signInManager.TwoFactorRecoveryCodeSignInAsync(normalized)
            : await signInManager.TwoFactorAuthenticatorSignInAsync(normalized, isPersistent: false, rememberClient: false);
        if (result.Succeeded)
            return await Succeeded(user, user.UserName ?? "", isRecoveryCode ? "signed in with a recovery code" : "signed in with two-step verification", cancellationToken);
        if (result.IsLockedOut)
        {
            await Failed(user.Id, user.UserName ?? "", "locked out", cancellationToken);
            return new SignInResult(SignInOutcome.LockedOut, ISignInService.LockedOutMessage);
        }
        await Failed(user.Id, user.UserName ?? "", isRecoveryCode ? "wrong recovery code" : "wrong verification code", cancellationToken);
        return new SignInResult(SignInOutcome.RequiresTwoFactor, ISignInService.WrongCodeMessage);
    }

    public async Task<bool> HasPendingTwoFactorAsync() => await signInManager.GetTwoFactorAuthenticationUserAsync() is not null;

    public async Task RefreshSignInAsync(CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } id) return;
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is { IsActive: true }) await signInManager.RefreshSignInAsync(user);
    }

    public async Task<bool> RefreshSignInWithTicketAsync(string? ticket, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(ticket) || currentUser.UserId is not { } id) return false;
        if (!SessionRefreshTickets.TryRead(dataProtection, ticket, out var ticketUserId, out var stamp) || ticketUserId != id) return false;
        var user = await userManager.FindByIdAsync(id.ToString());
        if (user is not { IsActive: true } || await userManager.GetSecurityStampAsync(user) != stamp) return false;
        await signInManager.RefreshSignInAsync(user);
        return true;
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is { } id)
        {
            audit.WriteFor(id, currentUser.UserName ?? "", AuditActions.SignOut, "ApplicationUser", id.ToString(), $"{currentUser.FullName} signed out");
            await db.SaveChangesAsync(cancellationToken);
        }
        await signInManager.SignOutAsync();
    }

    private async Task<SignInResult> Succeeded(ApplicationUser user, string userName, string what, CancellationToken cancellationToken)
    {
        var tracked = await db.Users.FirstAsync(u => u.Id == user.Id, cancellationToken);
        tracked.LastSignInAt = clock.UtcNow;
        audit.WriteFor(user.Id, user.UserName ?? userName, AuditActions.SignIn, "ApplicationUser", user.Id.ToString(), $"{user.FullName} {what}");
        await db.SaveChangesAsync(cancellationToken);
        var roles = (await access.GetAsync(user.Id, cancellationToken)).Roles;
        var mfaSetupRequired = !tracked.TwoFactorEnabled && MfaPolicy.IsRequiredFor(roles);
        return new SignInResult(SignInOutcome.Succeeded, null, mfaSetupRequired);
    }

    private async Task Failed(Guid? userId, string userName, string reason, CancellationToken cancellationToken)
    {
        // The summary never reveals to the client whether the account exists; it is only in the audit log.
        audit.WriteFor(userId, userName, AuditActions.SignInFailed, "ApplicationUser", userId?.ToString() ?? "-", $"Sign-in failed ({reason})");
        await db.SaveChangesAsync(cancellationToken);
    }
}
