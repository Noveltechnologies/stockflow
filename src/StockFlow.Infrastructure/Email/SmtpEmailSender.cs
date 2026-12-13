using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockFlow.Application.Abstractions;

namespace StockFlow.Infrastructure.Email;

/// <summary>SMTP settings: section <c>Email:Smtp</c> (the older <c>Smtp</c> section is read as a fallback).</summary>
public sealed class SmtpOptions
{
    public const string Section = "Email:Smtp";
    public const string LegacySection = "Smtp";
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "stockflow@localhost";

    /// <summary>
    /// Development/Testing fallback when no SMTP host is set: emails are written as .html files to this folder
    /// (relative paths are under the content root) so reset links can be tested. Default "App_Data/emails".
    /// Never used in Production.
    /// </summary>
    public string? PickupDirectory { get; set; }
}

/// <summary>
/// SMTP email sender (D12). Without a host: in Development/Testing each message is written to the pickup folder
/// (and recipient/subject logged); in other environments the message is not sent and a warning is logged.
/// Bodies are never logged — they may contain reset links (SEC-11).
/// </summary>
public sealed class SmtpEmailSender(IOptions<SmtpOptions> options, IHostEnvironment environment, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Host))
        {
            if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
            {
                var path = await WriteToPickupAsync(o, to, subject, htmlBody, cancellationToken);
                logger.LogInformation("SMTP not configured; email '{Subject}' to {Recipient} written to {Path}", subject, to, path);
            }
            else
            {
                logger.LogWarning("SMTP not configured; email '{Subject}' to {Recipient} not sent", subject, to);
            }
            return;
        }
        using var client = new SmtpClient(o.Host, o.Port) { EnableSsl = o.EnableSsl };
        if (!string.IsNullOrEmpty(o.UserName)) client.Credentials = new NetworkCredential(o.UserName, o.Password);
        using var message = new MailMessage(o.From, to, subject, htmlBody) { IsBodyHtml = true, BodyEncoding = Encoding.UTF8, SubjectEncoding = Encoding.UTF8 };
        await client.SendMailAsync(message, cancellationToken);
        logger.LogInformation("Email '{Subject}' sent to {Recipient}", subject, to);
    }

    /// <summary>The folder Development/Testing emails are written to.</summary>
    public static string PickupFolder(SmtpOptions o, IHostEnvironment environment)
    {
        var folder = string.IsNullOrWhiteSpace(o.PickupDirectory) ? Path.Combine("App_Data", "emails") : o.PickupDirectory;
        return Path.IsPathRooted(folder) ? folder : Path.Combine(environment.ContentRootPath, folder);
    }

    private async Task<string> WriteToPickupAsync(SmtpOptions o, string to, string subject, string htmlBody, CancellationToken cancellationToken)
    {
        var folder = PickupFolder(o, environment);
        Directory.CreateDirectory(folder);
        var safeTo = new string(to.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '@').Take(80).ToArray());
        var path = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{safeTo}-{Guid.NewGuid():N}.html");
        var document = $"""
            <!DOCTYPE html>
            <html><head><meta charset="utf-8"><title>{WebUtility.HtmlEncode(subject)}</title></head>
            <body>
            <p><strong>To:</strong> {WebUtility.HtmlEncode(to)}<br><strong>From:</strong> {WebUtility.HtmlEncode(o.From)}<br><strong>Subject:</strong> {WebUtility.HtmlEncode(subject)}</p>
            <hr>
            {htmlBody}
            </body></html>
            """;
        await File.WriteAllTextAsync(path, document, Encoding.UTF8, cancellationToken);
        return path;
    }
}
