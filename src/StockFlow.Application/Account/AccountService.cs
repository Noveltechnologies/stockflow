using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Account;

public sealed record MyAccountDto(
    Guid UserId, string FullName, string Email, IReadOnlyList<string> Roles, bool HasAllWarehouses,
    IReadOnlyList<string> Warehouses, bool TwoFactorEnabled, int RecoveryCodesLeft, bool MfaRequired);

public sealed record ProfileSaveRequest(string FullName);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);

public sealed record ForgotPasswordRequest(string Email);

public sealed record ResetPasswordRequest(string Token, string NewPassword, string ConfirmPassword);

/// <summary>S-04 setup data: the text key, the otpauth URI and the same URI as an SVG QR code.</summary>
public sealed record MfaSetupDto(
    bool TwoFactorEnabled, bool MfaRequired, string? SharedKey, string? AuthenticatorUri, string? QrCodeSvg,
    int RecoveryCodesLeft, bool SecurityStampChanged);

public sealed record MfaVerifyRequest(string? Code, string? RecoveryCode = null);

/// <summary>Recovery codes are shown once (S-04) and never stored in clear.</summary>
public sealed record RecoveryCodesDto(IReadOnlyList<string> RecoveryCodes);

/// <summary>
/// The user's own account (S-02..S-05, SEC-01/03/04): profile, password change and reset, MFA set up / reset and
/// recovery codes. Operations that change the security stamp end other sessions; the caller renews its own
/// cookie (API: ISignInService.RefreshSignInAsync; Blazor: ISessionRefreshTickets).
/// </summary>
public interface IAccountService
{
    Task<MyAccountDto> GetMyAccountAsync(CancellationToken cancellationToken = default);
    Task UpdateProfileAsync(ProfileSaveRequest request, CancellationToken cancellationToken = default);
    Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default);

    /// <summary>Anonymous. Sends a reset link when an active account exists; never reveals whether it does.</summary>
    Task RequestPasswordResetAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default);

    /// <summary>Anonymous. Expired or used token → validation_failed on "token" with <see cref="ExpiredLinkMessage"/>.</summary>
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default);

    /// <summary>True when the token in a reset link is still usable (S-03 shows the expired message up front).</summary>
    Task<bool> IsResetTokenValidAsync(string? token, CancellationToken cancellationToken = default);

    Task<MfaSetupDto> GetMfaSetupAsync(CancellationToken cancellationToken = default);
    Task<RecoveryCodesDto> VerifyMfaSetupAsync(string code, CancellationToken cancellationToken = default);
    Task<RecoveryCodesDto> RegenerateRecoveryCodesAsync(CancellationToken cancellationToken = default);
    Task ResetMfaAsync(CancellationToken cancellationToken = default);

    public const string ExpiredLinkMessage = "This link has expired. Request a new one.";
    public const string ForgotPasswordMessage = "If an account exists, we've emailed a link";
}

public sealed class AccountService(
    IStockFlowDbContext db,
    UserManager<ApplicationUser> users,
    ICurrentUser currentUser,
    IUserAccessService access,
    IAuditWriter audit,
    IEmailSender email,
    IPublicUrlProvider urls,
    ISettingsService settings) : IAccountService
{
    private const string EntityType = "ApplicationUser";
    private const string Issuer = "StockFlow";

    public async Task<MyAccountDto> GetMyAccountAsync(CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync();
        var a = await access.GetAsync(user.Id, cancellationToken);
        var warehouses = a.HasAllWarehouses
            ? []
            : await db.Warehouses.AsNoTracking().Where(w => a.WarehouseIds.Contains(w.WarehouseId)).OrderBy(w => w.Name)
                .Select(w => w.Name).ToListAsync(cancellationToken);
        return new MyAccountDto(user.Id, user.FullName, user.Email ?? "", a.Roles, a.HasAllWarehouses, warehouses,
            user.TwoFactorEnabled, user.TwoFactorEnabled ? await users.CountRecoveryCodesAsync(user) : 0, MfaPolicy.IsRequiredFor(a.Roles));
    }

    public async Task UpdateProfileAsync(ProfileSaveRequest request, CancellationToken cancellationToken = default)
    {
        new ValidationBuilder().Required(request.FullName, "fullName", "Full name", 150).ThrowIfAny();
        var user = await RequireUserAsync();
        var fullName = request.FullName.Trim();
        if (user.FullName == fullName) return;
        var before = user.FullName;
        user.FullName = fullName;
        audit.Write(AuditActions.Update, EntityType, user.Id.ToString(), $"{fullName} updated their profile",
            new Dictionary<string, FieldChange> { ["FullName"] = new(before, fullName) });
        await db.SaveChangesAsync(cancellationToken);
        access.Invalidate(user.Id);
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        var v = new ValidationBuilder()
            .When(string.IsNullOrEmpty(request.CurrentPassword), "currentPassword", "Current password is required.")
            .When(string.IsNullOrEmpty(request.NewPassword), "newPassword", "New password is required.")
            .When(request.NewPassword != request.ConfirmPassword, "confirmPassword", "The passwords don't match.");
        v.ThrowIfAny();
        var user = await RequireUserAsync();
        if (!await users.CheckPasswordAsync(user, request.CurrentPassword))
            throw AppException.Validation("currentPassword", "Current password is incorrect.");

        await db.ExecuteInTransactionAsync(async ct =>
        {
            var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            ThrowIfFailed(result, "newPassword");
            audit.Write(AuditActions.PasswordChange, EntityType, user.Id.ToString(), $"{user.FullName} changed their password");
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
    }

    public async Task RequestPasswordResetAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default)
    {
        var address = (request.Email ?? "").Trim();
        if (address.Length == 0 || address.Length > 256) return;
        var user = await users.FindByEmailAsync(address);
        if (user is null || !user.IsActive) return; // same answer either way (SEC-02)
        await new PasswordResetMailer(users, email, urls, settings).SendAsync(user, newUser: false, cancellationToken);
        audit.WriteFor(user.Id, user.UserName ?? address, AuditActions.PasswordReset, EntityType, user.Id.ToString(),
            $"Password reset link sent to {user.FullName}");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> IsResetTokenValidAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (!ResetLinkToken.TryParse(token, out var userId, out var identityToken)) return false;
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null || !user.IsActive) return false;
        return await users.VerifyUserTokenAsync(user, users.Options.Tokens.PasswordResetTokenProvider,
            UserManager<ApplicationUser>.ResetPasswordTokenPurpose, identityToken);
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        new ValidationBuilder()
            .When(string.IsNullOrEmpty(request.NewPassword), "newPassword", "New password is required.")
            .When(request.NewPassword != request.ConfirmPassword, "confirmPassword", "The passwords don't match.")
            .ThrowIfAny();
        if (!ResetLinkToken.TryParse(request.Token, out var userId, out var identityToken)) throw Expired();
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null || !user.IsActive) throw Expired();
        if (!await users.VerifyUserTokenAsync(user, users.Options.Tokens.PasswordResetTokenProvider,
                UserManager<ApplicationUser>.ResetPasswordTokenPurpose, identityToken))
            throw Expired();

        // Policy problems first, so a weak password does not consume the link.
        var policyErrors = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var r = await validator.ValidateAsync(users, user, request.NewPassword);
            if (!r.Succeeded) policyErrors.AddRange(r.Errors.Select(e => e.Description));
        }
        if (policyErrors.Count > 0)
            throw AppException.Validation(policyErrors.Distinct().Select(e => new FieldError(ErrorCodes.ValidationFailed, "newPassword", e)).ToList());

        await db.ExecuteInTransactionAsync(async ct =>
        {
            // ResetPasswordAsync re-validates the token and updates the security stamp, so the link works once (SEC-04).
            var result = await users.ResetPasswordAsync(user, identityToken, request.NewPassword);
            if (!result.Succeeded)
            {
                if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken))) throw Expired();
                ThrowIfFailed(result, "newPassword");
            }
            await users.ResetAccessFailedCountAsync(user);
            await users.SetLockoutEndDateAsync(user, null);
            audit.WriteFor(user.Id, user.UserName ?? "", AuditActions.PasswordReset, EntityType, user.Id.ToString(),
                $"{user.FullName} reset their password");
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
        access.Invalidate(user.Id);
    }

    public async Task<MfaSetupDto> GetMfaSetupAsync(CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync();
        var a = await access.GetAsync(user.Id, cancellationToken);
        var required = MfaPolicy.IsRequiredFor(a.Roles);
        if (user.TwoFactorEnabled)
            return new MfaSetupDto(true, required, null, null, null, await users.CountRecoveryCodesAsync(user), false);

        var key = await users.GetAuthenticatorKeyAsync(user);
        var created = false;
        if (string.IsNullOrEmpty(key))
        {
            await users.ResetAuthenticatorKeyAsync(user); // also updates the security stamp
            key = await users.GetAuthenticatorKeyAsync(user);
            created = true;
        }
        var uri = AuthenticatorUri(user.Email ?? user.UserName ?? "user", key!);
        return new MfaSetupDto(false, required, FormatKey(key!), uri, QrSvg(uri), 0, created);
    }

    public async Task<RecoveryCodesDto> VerifyMfaSetupAsync(string code, CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync();
        if (user.TwoFactorEnabled) throw AppException.Validation("code", "Two-step verification is already on.");
        var normalized = NormalizeCode(code);
        if (normalized.Length != 6 || !normalized.All(char.IsAsciiDigit))
            throw AppException.Validation("code", "Enter the 6-digit code from your authenticator app.");
        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, normalized))
            throw AppException.Validation("code", "That code isn't valid. Enter the current code from your app.");

        return await db.ExecuteInTransactionAsync(async ct =>
        {
            ThrowIfFailed(await users.SetTwoFactorEnabledAsync(user, true), "code");
            var codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, MfaPolicy.RecoveryCodeCount))?.ToList() ?? [];
            audit.Write(AuditActions.MfaChange, EntityType, user.Id.ToString(), $"{user.FullName} turned on two-step verification",
                new Dictionary<string, FieldChange> { ["TwoFactorEnabled"] = new(false, true) });
            await db.SaveChangesAsync(ct);
            return new RecoveryCodesDto(codes);
        }, cancellationToken);
    }

    public async Task<RecoveryCodesDto> RegenerateRecoveryCodesAsync(CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync();
        if (!user.TwoFactorEnabled) throw AppException.Validation("code", "Set up two-step verification first.");
        return await db.ExecuteInTransactionAsync(async ct =>
        {
            var codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, MfaPolicy.RecoveryCodeCount))?.ToList() ?? [];
            audit.Write(AuditActions.MfaChange, EntityType, user.Id.ToString(), $"{user.FullName} generated new recovery codes");
            await db.SaveChangesAsync(ct);
            return new RecoveryCodesDto(codes);
        }, cancellationToken);
    }

    public async Task ResetMfaAsync(CancellationToken cancellationToken = default)
    {
        var user = await RequireUserAsync();
        var wasEnabled = user.TwoFactorEnabled;
        await db.ExecuteInTransactionAsync(async ct =>
        {
            ThrowIfFailed(await users.SetTwoFactorEnabledAsync(user, false), "code");
            ThrowIfFailed(await users.ResetAuthenticatorKeyAsync(user), "code");
            audit.Write(AuditActions.MfaChange, EntityType, user.Id.ToString(), $"{user.FullName} reset two-step verification",
                new Dictionary<string, FieldChange> { ["TwoFactorEnabled"] = new(wasEnabled, false) });
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
    }

    private async Task<ApplicationUser> RequireUserAsync()
    {
        var id = currentUser.RequireUserId();
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null || !user.IsActive) throw AppException.Unauthenticated();
        return user;
    }

    private static AppException Expired() =>
        new(ErrorCodes.ValidationFailed, IAccountService.ExpiredLinkMessage,
            [new FieldError(ErrorCodes.ValidationFailed, "token", IAccountService.ExpiredLinkMessage)]);

    private static void ThrowIfFailed(IdentityResult result, string field)
    {
        if (result.Succeeded) return;
        throw AppException.Validation(result.Errors.Select(e => new FieldError(ErrorCodes.ValidationFailed, field, e.Description)).ToList());
    }

    private static string NormalizeCode(string? code) => (code ?? "").Replace(" ", "").Replace("-", "").Trim();

    private static string FormatKey(string key)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < key.Length; i += 4)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(key.AsSpan(i, Math.Min(4, key.Length - i)));
        }
        return sb.ToString().ToLowerInvariant();
    }

    private static string AuthenticatorUri(string account, string key) =>
        $"otpauth://totp/{Uri.EscapeDataString(Issuer)}:{Uri.EscapeDataString(account)}?secret={key}&issuer={Uri.EscapeDataString(Issuer)}&digits=6";

    /// <summary>Server-side SVG QR code of the otpauth URI (no external service sees the secret).</summary>
    public static string QrSvg(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
        return new SvgQRCode(data).GetGraphic(5);
    }
}
