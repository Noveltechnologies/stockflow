using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Infrastructure.Identity;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>SEC-01..SEC-04 and the account audit events (AUD-01) over the real cookie path.</summary>
[Collection(WebCollection.Name)]
public class AccountSecurityTests(StockFlowWebFactory factory)
{
    [Fact]
    public async Task SEC01_common_password_and_policy_are_rejected_when_changing_password()
    {
        var (_, email) = await AdminTestKit.CreateUserAsync(factory, Roles.Viewer);
        await using var scope = await factory.ScopeForAsync(email);
        var account = scope.ServiceProvider.GetRequiredService<IAccountService>();

        var common = await Assert.ThrowsAsync<AppException>(() =>
            account.ChangePasswordAsync(new ChangePasswordRequest(AdminTestKit.Password, "Password123", "Password123")));
        Assert.Contains(common.Errors, e => e.Field == "newPassword" && e.Detail == PasswordPolicy.CommonPasswordMessage);

        var weak = await Assert.ThrowsAsync<AppException>(() =>
            account.ChangePasswordAsync(new ChangePasswordRequest(AdminTestKit.Password, "short1A", "short1A")));
        Assert.Contains(weak.Errors, e => e.Field == "newPassword");

        await account.ChangePasswordAsync(new ChangePasswordRequest(AdminTestKit.Password, "Brisk-Harbour-42", "Brisk-Harbour-42"));
        var db = factory.Db(scope);
        var id = (await db.Users.SingleAsync(u => u.Email == email)).Id.ToString();
        Assert.True(await db.AuditLogs.AnyAsync(a => a.EntityId == id && a.Action == AuditActions.PasswordChange));
    }

    [Fact]
    public async Task SEC02_five_wrong_passwords_lock_the_account_with_generic_messages()
    {
        var (id, email) = await AdminTestKit.CreateUserAsync(factory, Roles.Viewer);
        var client = factory.ClientFor(null);

        var unknown = await (await AdminTestKit.SignInAsync(client, "nobody@test.local", "Whatever123")).JsonAsync();
        Assert.Equal(ISignInService.WrongCredentialsMessage, unknown.GetProperty("message").GetString());
        for (var i = 0; i < 5; i++)
        {
            var wrong = await AdminTestKit.SignInAsync(client, email, "Wrong-Password-1");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        var locked = await AdminTestKit.SignInAsync(client, email); // right password, but locked
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Equal(ISignInService.LockedOutMessage, (await locked.JsonAsync()).GetProperty("message").GetString());

        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        Assert.True(await db.AuditLogs.CountAsync(a => a.EntityId == id.ToString() && a.Action == AuditActions.SignInFailed) >= 5);
    }

    [Fact]
    public async Task SEC03_admin_without_MFA_is_held_at_setup_until_MFA_is_on_then_signs_in_with_code_or_recovery_code()
    {
        var (id, email) = await AdminTestKit.CreateUserAsync(factory, Roles.SystemAdministrator);
        var client = factory.ClientFor(null);

        var signIn = await (await AdminTestKit.SignInAsync(client, email)).JsonAsync();
        Assert.True(signIn.GetProperty("data").GetProperty("mfaSetupRequired").GetBoolean());

        // Nothing but MFA setup (and me / sign-out) works: API 403 with the setup message, pages redirect to /account/mfa.
        var blocked = await client.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal(MfaPolicy.RequiredMessage, (await blocked.JsonAsync()).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/dashboard")).StatusCode);
        var page = await client.GetAsync("/admin/users");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.StartsWith(MfaPolicy.SetupPath, page.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(MfaPolicy.SetupPath)).StatusCode);

        // S-04: key + QR, wrong code refused, right code turns MFA on and returns 10 recovery codes.
        var setup = (await (await client.PostAsync("/api/v1/auth/mfa/setup", null)).JsonAsync()).GetProperty("data");
        var key = setup.GetProperty("sharedKey").GetString()!;
        Assert.Contains("<svg", setup.GetProperty("qrCodeSvg").GetString());
        var wrongCode = AdminTestKit.Totp(key) == "000000" ? "111111" : "000000";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { code = wrongCode })).StatusCode);
        var verify = await client.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { code = AdminTestKit.Totp(key) });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var codes = (await verify.JsonAsync()).GetProperty("data").GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(MfaPolicy.RecoveryCodeCount, codes.Count);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/users")).StatusCode);

        // Next sign-in needs the second step; a recovery code works once.
        await client.PostAsync("/api/v1/auth/sign-out", null);
        var step1 = (await (await AdminTestKit.SignInAsync(client, email)).JsonAsync()).GetProperty("data");
        Assert.True(step1.GetProperty("requiresMfa").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        var step2 = await client.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { recoveryCode = codes[0] });
        Assert.Equal(HttpStatusCode.OK, step2.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/users")).StatusCode);

        await client.PostAsync("/api/v1/auth/sign-out", null);
        await AdminTestKit.SignInAsync(client, email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { recoveryCode = codes[0] })).StatusCode);

        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var audit = await factory.Db(scope).AuditLogs.Where(a => a.EntityId == id.ToString()).ToListAsync();
        Assert.Contains(audit, a => a.Action == AuditActions.MfaChange && a.ChangesJson!.Contains("TwoFactorEnabled"));
        Assert.Contains(audit, a => a.Action == AuditActions.SignIn);
        Assert.Contains(audit, a => a.Action == AuditActions.SignOut);
    }

    [Fact]
    public async Task SEC04_reset_link_works_once()
    {
        var (id, email) = await AdminTestKit.CreateUserAsync(factory, Roles.Viewer);
        string token;
        await using (var scope = await factory.ScopeForAsync(Users.Admin))
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(id.ToString()))!;
            token = ResetLinkToken.Compose(user.Id, await users.GeneratePasswordResetTokenAsync(user));
        }

        await using (var anonymous = await factory.ScopeForAsync(null))
        {
            var account = anonymous.ServiceProvider.GetRequiredService<IAccountService>();
            Assert.True(await account.IsResetTokenValidAsync(token));
            var common = await Assert.ThrowsAsync<AppException>(() => account.ResetPasswordAsync(new ResetPasswordRequest(token, "Qwerty12345", "Qwerty12345")));
            Assert.Contains(common.Errors, e => e.Field == "newPassword"); // policy failures do not use up the link
            await account.ResetPasswordAsync(new ResetPasswordRequest(token, "Calm-River-2026", "Calm-River-2026"));

            Assert.False(await account.IsResetTokenValidAsync(token));
            var second = await Assert.ThrowsAsync<AppException>(() => account.ResetPasswordAsync(new ResetPasswordRequest(token, "Other-River-2026", "Other-River-2026")));
            Assert.Contains(second.Errors, e => e.Field == "token" && e.Detail == IAccountService.ExpiredLinkMessage);
        }

        Assert.Equal(HttpStatusCode.OK, (await AdminTestKit.SignInAsync(factory.ClientFor(null), email, "Calm-River-2026")).StatusCode);
        await using var check = await factory.ScopeForAsync(Users.Admin);
        Assert.True(await factory.Db(check).AuditLogs.AnyAsync(a => a.EntityId == id.ToString() && a.Action == AuditActions.PasswordReset));
    }

    [Fact]
    public async Task SEC04_reset_token_expires_after_one_hour_by_the_clock()
    {
        var (id, _) = await AdminTestKit.CreateUserAsync(factory, Roles.Viewer);
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(id.ToString()))!;
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero));
        var provider = new ExpiringPasswordResetTokenProvider(scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>(), clock);

        var token = await provider.GenerateAsync("ResetPassword", users, user);
        clock.Now = clock.Now.AddMinutes(59);
        Assert.True(await provider.ValidateAsync("ResetPassword", token, users, user));
        clock.Now = clock.Now.AddMinutes(2);
        Assert.False(await provider.ValidateAsync("ResetPassword", token, users, user));
    }

    [Fact]
    public async Task Forgot_password_answers_the_same_for_unknown_and_known_accounts()
    {
        var (_, email) = await AdminTestKit.CreateUserAsync(factory, Roles.Viewer);
        var client = factory.ClientFor(null);
        var known = await (await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email })).JsonAsync();
        var unknown = await (await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "nobody@test.local" })).JsonAsync();
        Assert.Equal(IAccountService.ForgotPasswordMessage, known.GetProperty("message").GetString());
        Assert.Equal(known.GetProperty("message").GetString(), unknown.GetProperty("message").GetString());
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
