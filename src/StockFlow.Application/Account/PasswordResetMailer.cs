using System.Buffers.Text;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Identity;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Identity;
using StockFlow.Application.Settings;

namespace StockFlow.Application.Account;

/// <summary>
/// The token in a reset link (S-03 <c>/reset-password?token=</c>): "{userId:N}.{base64url(identity token)}". The
/// identity token itself is time-limited (1 hour) and bound to the security stamp, so it works once (SEC-04).
/// </summary>
public static class ResetLinkToken
{
    public static string Compose(Guid userId, string identityToken) =>
        $"{userId:N}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(identityToken))}";

    public static bool TryParse(string? token, out Guid userId, out string identityToken)
    {
        userId = Guid.Empty;
        identityToken = "";
        if (string.IsNullOrWhiteSpace(token)) return false;
        var dot = token.IndexOf('.');
        if (dot <= 0 || !Guid.TryParseExact(token[..dot], "N", out userId)) return false;
        try
        {
            identityToken = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token.AsSpan(dot + 1)));
            return identityToken.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>Builds and sends password-reset / set-password emails (S-02, S-43). Never logs the link (SEC-11).</summary>
internal sealed class PasswordResetMailer(UserManager<ApplicationUser> users, IEmailSender email, IPublicUrlProvider urls, ISettingsService settings)
{
    public async Task SendAsync(ApplicationUser user, bool newUser, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(user.Email)) return;
        var identityToken = await users.GeneratePasswordResetTokenAsync(user);
        var token = ResetLinkToken.Compose(user.Id, identityToken);
        var link = $"{urls.BaseUrl}/reset-password?token={Uri.EscapeDataString(token)}{(newUser ? "&welcome=1" : "")}";
        var company = (await settings.GetAsync(cancellationToken)).CompanyName;
        if (string.IsNullOrWhiteSpace(company)) company = "StockFlow";
        var name = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(user.FullName) ? user.Email : user.FullName);
        var safeLink = WebUtility.HtmlEncode(link);
        var (subject, intro, action) = newUser
            ? ($"Set your {company} password", $"An account has been created for you in {WebUtility.HtmlEncode(company)} StockFlow.", "Set your password")
            : ($"Reset your {company} password", "We received a request to reset your StockFlow password.", "Reset your password");
        var body = $"""
            <p>Hello {name},</p>
            <p>{intro}</p>
            <p><a href="{safeLink}">{action}</a></p>
            <p>The link works once and expires in 1 hour. If you didn't ask for this, you can ignore this email.</p>
            """;
        await email.SendAsync(user.Email, subject, body, cancellationToken);
    }
}
