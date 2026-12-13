namespace StockFlow.Application.Account;

public enum SignInOutcome { Succeeded, Failed, LockedOut, RequiresTwoFactor }

public sealed record SignInResult(SignInOutcome Outcome, string? Message)
{
    public bool Succeeded => Outcome == SignInOutcome.Succeeded;
}

/// <summary>
/// Cookie sign-in/out with lockout and auditing (S-01, SEC-02). Implemented in Infrastructure over SignInManager.
/// Must run in an HTTP request (static SSR form post or API call) because it writes the auth cookie.
/// </summary>
public interface ISignInService
{
    public const string WrongCredentialsMessage = "Email or password is incorrect.";
    public const string LockedOutMessage = "Too many attempts. Try again in 15 minutes.";

    Task<SignInResult> PasswordSignInAsync(string email, string password, bool rememberMe = false, CancellationToken cancellationToken = default);

    Task SignOutAsync(CancellationToken cancellationToken = default);
}
