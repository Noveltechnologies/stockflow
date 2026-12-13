using StockFlow.Application.Security;

namespace StockFlow.Application.Account;

/// <summary>Absolute base URL of the application for links in emails (config <c>App:PublicBaseUrl</c>, else the current request).</summary>
public interface IPublicUrlProvider
{
    /// <summary>e.g. "https://stockflow.example.com" (no trailing slash).</summary>
    string BaseUrl { get; }
}

/// <summary>
/// One-time tickets that let a Blazor circuit renew the auth cookie after an operation that changed the user's
/// security stamp (password change, profile security changes). The ticket is bound to the user and the new
/// security stamp and lives one minute, so a stolen old cookie cannot be renewed with it.
/// </summary>
public interface ISessionRefreshTickets
{
    /// <summary>Ticket for the signed-in user with their current security stamp.</summary>
    Task<string> CreateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Marks a page or API action that a System Administrator who has not set up MFA may still use (SEC-03):
/// the MFA setup page and endpoints, sign-out and /auth/me. Everything else is blocked until MFA is on.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowWithoutMfaAttribute : Attribute;

/// <summary>SEC-03: TOTP MFA is mandatory for System Administrators, optional for everyone else.</summary>
public static class MfaPolicy
{
    public const int RecoveryCodeCount = 10;
    public const string SetupPath = "/account/mfa";
    public const string FailureReason = "mfa_setup_required";
    public const string RequiredMessage = "Set up two-step verification to continue.";

    public static bool IsRequiredFor(IEnumerable<string> roleNames) =>
        roleNames.Any(r => string.Equals(r, Roles.SystemAdministrator, StringComparison.OrdinalIgnoreCase));
}
