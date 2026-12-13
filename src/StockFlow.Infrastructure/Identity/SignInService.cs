using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Account;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Domain.Audit;
using SignInResult = StockFlow.Application.Account.SignInResult;

namespace StockFlow.Infrastructure.Identity;

/// <summary>Password sign-in with lockout (5 failures / 15 min), inactive-user rejection and audit entries (AUD-01).</summary>
public sealed class SignInService(
    ApplicationSignInManager signInManager,
    UserManager<ApplicationUser> userManager,
    IStockFlowDbContext db,
    IAuditWriter audit,
    ICurrentUser currentUser,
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
        if (result.Succeeded)
        {
            var tracked = await db.Users.FirstAsync(u => u.Id == user.Id, cancellationToken);
            tracked.LastSignInAt = clock.UtcNow;
            audit.WriteFor(user.Id, user.UserName ?? email, AuditActions.SignIn, "ApplicationUser", user.Id.ToString(), $"{user.FullName} signed in");
            await db.SaveChangesAsync(cancellationToken);
            return new SignInResult(SignInOutcome.Succeeded, null);
        }
        if (result.RequiresTwoFactor) return new SignInResult(SignInOutcome.RequiresTwoFactor, null);
        if (result.IsLockedOut)
        {
            await Failed(user.Id, user.UserName ?? email, "locked out", cancellationToken);
            return new SignInResult(SignInOutcome.LockedOut, ISignInService.LockedOutMessage);
        }
        await Failed(user.Id, user.UserName ?? email, "wrong password", cancellationToken);
        return new SignInResult(SignInOutcome.Failed, ISignInService.WrongCredentialsMessage);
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

    private async Task Failed(Guid? userId, string userName, string reason, CancellationToken cancellationToken)
    {
        // The summary never reveals to the client whether the account exists; it is only in the audit log.
        audit.WriteFor(userId, userName, AuditActions.SignInFailed, "ApplicationUser", userId?.ToString() ?? "-", $"Sign-in failed ({reason})");
        await db.SaveChangesAsync(cancellationToken);
    }
}
