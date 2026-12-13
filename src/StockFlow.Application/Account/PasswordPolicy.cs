using System.Reflection;
using Microsoft.AspNetCore.Identity;
using StockFlow.Application.Identity;

namespace StockFlow.Application.Account;

/// <summary>
/// SEC-01 password policy as shown in the S-03/S-05 checklist: 10+ characters, upper case, lower case, digit, and
/// not one of the 10,000 most common passwords. Identity enforces the first four (IdentityOptions.Password);
/// <see cref="CommonPasswordValidator"/> enforces the last.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;

    public sealed record Rule(string Key, string Label, Func<string, bool> IsMet);

    /// <summary>Checklist rules in display order.</summary>
    public static readonly IReadOnlyList<Rule> Rules =
    [
        new("length", "At least 10 characters", p => p.Length >= MinLength),
        new("upper", "An upper-case letter", p => p.Any(char.IsUpper)),
        new("lower", "A lower-case letter", p => p.Any(char.IsLower)),
        new("digit", "A digit", p => p.Any(char.IsDigit)),
    ];

    public const string CommonPasswordMessage = "This password is too common. Choose a less predictable one.";

    private static readonly Lazy<HashSet<string>> Common = new(Load);

    /// <summary>Number of entries in the embedded list (for tests).</summary>
    public static int CommonPasswordCount => Common.Value.Count;

    /// <summary>True when the password (case-insensitive) is in the embedded list of common passwords.</summary>
    public static bool IsCommon(string? password) =>
        !string.IsNullOrEmpty(password) && Common.Value.Contains(password.Trim().ToLowerInvariant());

    /// <summary>All policy problems of a password (empty when it satisfies the policy).</summary>
    public static IReadOnlyList<string> Problems(string? password)
    {
        password ??= "";
        var problems = Rules.Where(r => !r.IsMet(password)).Select(r => r.Label).ToList();
        if (problems.Count > 0) return ["Password needs: " + string.Join(", ", problems).ToLowerInvariant() + "."];
        return IsCommon(password) ? [CommonPasswordMessage] : [];
    }

    private static HashSet<string> Load()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("StockFlow.Application.Account.CommonPasswords.txt")
                           ?? throw new InvalidOperationException("Embedded common-password list is missing.");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            var value = line.Trim();
            if (value.Length == 0 || value.StartsWith('#')) continue;
            set.Add(value.ToLowerInvariant());
        }
        return set;
    }
}

/// <summary>Rejects the 10,000 most common passwords (SEC-01). Registered with Identity in Infrastructure.</summary>
public sealed class CommonPasswordValidator : IPasswordValidator<ApplicationUser>
{
    public const string ErrorCode = "CommonPassword";

    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        if (PasswordPolicy.IsCommon(password))
            return Task.FromResult(IdentityResult.Failed(new IdentityError { Code = ErrorCode, Description = PasswordPolicy.CommonPasswordMessage }));
        // Also reject the email / user name as the password.
        if (!string.IsNullOrEmpty(password) && (string.Equals(password, user.Email, StringComparison.OrdinalIgnoreCase)
                                                || string.Equals(password, user.UserName, StringComparison.OrdinalIgnoreCase)))
            return Task.FromResult(IdentityResult.Failed(new IdentityError { Code = ErrorCode, Description = "Your password can't be your email address." }));
        return Task.FromResult(IdentityResult.Success);
    }
}
