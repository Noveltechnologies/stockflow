namespace StockFlow.Web.Components.Account;

/// <summary>Return URLs: only local paths (no open redirect), never back to the sign-in or account-step pages.</summary>
public static class LocalUrl
{
    public static string Safe(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\")
        && !url.StartsWith("/sign-in", StringComparison.OrdinalIgnoreCase)
        && !url.StartsWith("/account/mfa", StringComparison.OrdinalIgnoreCase)
        && !url.StartsWith("/account/session-refresh", StringComparison.OrdinalIgnoreCase)
            ? url
            : "/";
}
