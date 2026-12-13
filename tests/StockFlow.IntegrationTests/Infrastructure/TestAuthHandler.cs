using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockFlow.Application.Identity;

namespace StockFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Authenticates a request as the seeded user named in the <c>X-Test-User</c> header (email). Requests without
/// the header fall through to the real Identity cookie, so sign-in tests exercise the production path.
/// Permissions and warehouse scope come from the database exactly as for a real sign-in.
/// </summary>
public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    UserManager<ApplicationUser> users, IUserClaimsPrincipalFactory<ApplicationUser> principals)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string UserHeader = "X-Test-User";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var email = Request.Headers[UserHeader].ToString();
        if (string.IsNullOrEmpty(email)) return AuthenticateResult.NoResult();
        var user = await users.FindByEmailAsync(email);
        if (user is null) return AuthenticateResult.Fail($"No seeded user {email}.");
        var principal = await principals.CreateAsync(user);
        var identity = new ClaimsIdentity(principal.Claims, SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
