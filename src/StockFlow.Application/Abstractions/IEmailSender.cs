namespace StockFlow.Application.Abstractions;

/// <summary>Outgoing email (D12: SMTP or a transactional provider). Never log message bodies (they may hold tokens).</summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default);
}
