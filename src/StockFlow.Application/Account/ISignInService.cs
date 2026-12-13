namespace StockFlow.Application.Account;

public enum SignInOutcome { Succeeded, Failed, LockedOut, RequiresTwoFactor }

/// <param name="MfaSetupRequired">Signed in, but the user must set up MFA before using the app (SEC-03, System Administrators).</param>
public sealed record SignInResult(SignInOutcome Outcome, string? Message, bool MfaSetupRequired = false)
{
    public bool Succeeded => Outcome == SignInOutcome.Succeeded;
}

/// <summary>
/// Cookie sign-in/out with lockout and auditing (S-01, SEC-02, SEC-03). Implemented in Infrastructure over SignInManager.
/// Must run in an HTTP request (static SSR form post or API call) because it writes the auth cookie.
/// </summary>
public interface ISignInService
{
    public const string WrongCredentialsMessage = "Email or password is incorrect.";
    public const string LockedOutMessage = "Too many attempts. Try again in 15 minutes.";
    public const string WrongCodeMessage = "That code isn't valid. Try again.";
    public const string CodeStepExpiredMessage = "Your sign-in timed out. Enter your email and password again.";

    Task<SignInResult> PasswordSignInAsync(string email, string password, bool rememberMe = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Second step after <see cref="SignInOutcome.RequiresTwoFactor"/>: a 6-digit authenticator code, or a one-time
    /// recovery code when <paramref name="isRecoveryCode"/> (U5). Uses the two-factor cookie set by the first step.
    /// </summary>
    Task<SignInResult> TwoFactorSignInAsync(string code, bool isRecoveryCode, CancellationToken cancellationToken = default);

    /// <summary>True while a password step is waiting for its second factor (the two-factor cookie is present).</summary>
    Task<bool> HasPendingTwoFactorAsync();

    /// <summary>Re-issues the signed-in user's cookie (new security stamp) after a password or MFA change.</summary>
    Task RefreshSignInAsync(CancellationToken cancellationToken = default);

    /// <summary>Re-issues the cookie when <paramref name="ticket"/> from ISessionRefreshTickets is valid for the signed-in user.</summary>
    Task<bool> RefreshSignInWithTicketAsync(string? ticket, CancellationToken cancellationToken = default);

    Task SignOutAsync(CancellationToken cancellationToken = default);
}
