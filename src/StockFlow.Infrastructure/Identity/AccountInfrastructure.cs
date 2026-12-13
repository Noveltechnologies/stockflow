using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Application.Security;

namespace StockFlow.Infrastructure.Identity;

/// <summary>
/// Password-reset token provider (SEC-04): data-protected payload with creation time, user, purpose and security
/// stamp. Valid for <see cref="Lifespan"/> by the injected <see cref="TimeProvider"/> (testable) and only while
/// the security stamp is unchanged — a successful reset changes the stamp, so a link works once.
/// </summary>
public sealed class ExpiringPasswordResetTokenProvider(IDataProtectionProvider dataProtection, TimeProvider clock)
    : IUserTwoFactorTokenProvider<ApplicationUser>
{
    public const string ProviderName = "StockFlowPasswordReset";
    public static readonly TimeSpan Lifespan = TimeSpan.FromHours(1);
    private readonly IDataProtector _protector = dataProtection.CreateProtector("StockFlow.PasswordResetToken.v1");

    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<ApplicationUser> manager, ApplicationUser user) => Task.FromResult(false);

    public async Task<string> GenerateAsync(string purpose, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        var stamp = manager.SupportsUserSecurityStamp ? await manager.GetSecurityStampAsync(user) : "";
        var payload = string.Join('\n', clock.GetUtcNow().UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            await manager.GetUserIdAsync(user), purpose, stamp);
        return Convert.ToBase64String(_protector.Protect(Encoding.UTF8.GetBytes(payload)));
    }

    public async Task<bool> ValidateAsync(string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        string[] parts;
        try
        {
            parts = Encoding.UTF8.GetString(_protector.Unprotect(Convert.FromBase64String(token))).Split('\n');
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
        if (parts.Length != 4 || !long.TryParse(parts[0], out var ticks)) return false;
        var created = new DateTimeOffset(ticks, TimeSpan.Zero);
        if (clock.GetUtcNow() > created + Lifespan) return false;
        if (parts[1] != await manager.GetUserIdAsync(user) || parts[2] != purpose) return false;
        var stamp = manager.SupportsUserSecurityStamp ? await manager.GetSecurityStampAsync(user) : "";
        return parts[3] == stamp;
    }
}

/// <summary>One-time, one-minute tickets for renewing the cookie from a Blazor circuit (see ISessionRefreshTickets).</summary>
public sealed class SessionRefreshTickets(IDataProtectionProvider dataProtection, ICurrentUser currentUser, IServiceScopeFactory scopes)
    : ISessionRefreshTickets
{
    private const string Purpose = "StockFlow.SessionRefreshTicket.v1";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    public async Task<string> CreateAsync(CancellationToken cancellationToken = default)
    {
        var userId = currentUser.RequireUserId();
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw AppException.Unauthenticated();
        var stamp = await users.GetSecurityStampAsync(user);
        return dataProtection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Protect($"{userId:N}\n{stamp}", Lifetime);
    }

    public static bool TryRead(IDataProtectionProvider dataProtection, string ticket, out Guid userId, out string stamp)
    {
        userId = Guid.Empty;
        stamp = "";
        try
        {
            var parts = dataProtection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(ticket).Split('\n');
            if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out userId)) return false;
            stamp = parts[1];
            return true;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }
}

/// <summary>Base URL for links in emails: <c>App:PublicBaseUrl</c>, else the current request, else localhost.</summary>
public sealed class PublicUrlProvider(IConfiguration configuration, IHttpContextAccessor http) : IPublicUrlProvider
{
    public string BaseUrl
    {
        get
        {
            var configured = configuration["App:PublicBaseUrl"];
            if (!string.IsNullOrWhiteSpace(configured)) return configured.TrimEnd('/');
            var request = http.HttpContext?.Request;
            if (request is not null && request.Host.HasValue) return $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
            return "http://localhost:5168";
        }
    }
}

/// <summary>SEC-03: a System Administrator must have MFA on before using anything but the MFA setup itself.</summary>
public sealed class MfaEnrolledRequirement : IAuthorizationRequirement
{
    public static readonly MfaEnrolledRequirement Instance = new();
}

/// <summary>
/// Part of every authenticated policy (default policy and every permission policy). Applies to Identity cookie
/// sessions — the only interactive scheme. Endpoints marked <see cref="AllowWithoutMfaAttribute"/> are exempt.
/// The failure reason <see cref="MfaPolicy.FailureReason"/> makes pages redirect to /account/mfa and the API
/// answer 403 with "Set up two-step verification to continue.".
/// </summary>
public sealed class MfaEnrolledHandler(IUserAccessService access, IServiceScopeFactory scopes) : AuthorizationHandler<MfaEnrolledRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, MfaEnrolledRequirement requirement)
    {
        var user = context.User;
        if (user.Identity is not { IsAuthenticated: true } identity) return; // RequireAuthenticatedUser decides
        if (identity.AuthenticationType != IdentityConstants.ApplicationScheme || IsExempt(context.Resource))
        {
            context.Succeed(requirement);
            return;
        }
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return;
        var a = await access.GetAsync(userId);
        if (!MfaPolicy.IsRequiredFor(a.Roles))
        {
            context.Succeed(requirement);
            return;
        }
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IStockFlowDbContext>();
        var enabled = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TwoFactorEnabled).FirstOrDefaultAsync();
        if (enabled) context.Succeed(requirement);
        else context.Fail(new AuthorizationFailureReason(this, MfaPolicy.FailureReason));
    }

    private static bool IsExempt(object? resource) => resource switch
    {
        HttpContext http => http.GetEndpoint()?.Metadata.GetMetadata<AllowWithoutMfaAttribute>() is not null,
        RouteData route => route.PageType.IsDefined(typeof(AllowWithoutMfaAttribute), inherit: true),
        _ => false,
    };
}
