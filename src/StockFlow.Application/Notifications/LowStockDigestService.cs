using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Settings;
using StockFlow.Domain.Setup;

namespace StockFlow.Application.Notifications;

public sealed record LowStockDigestLine(string Sku, string Product, string Warehouse, decimal Available, decimal Minimum);

/// <param name="Sent">True when the digest went out in this call.</param>
public sealed record LowStockDigestResult(bool Sent, string? SkippedBecause, DateOnly BusinessDate, IReadOnlyList<string> Recipients, IReadOnlyList<LowStockDigestLine> Lines);

/// <summary>
/// Daily low-stock digest (M8-04, BR-INV-10): at the configured business-time send time, when enabled, emails the
/// low-stock pairs of all warehouses to the recipients. Sent at most once per business day (an audit row of the
/// sending marks the day). Runs as the system (no user, all warehouses).
/// </summary>
public interface ILowStockDigestService
{
    /// <summary>Sends today's digest if it is enabled, the send time has passed and it has not been sent today.</summary>
    Task<LowStockDigestResult> SendIfDueAsync(CancellationToken cancellationToken = default);

    public const string AuditAction = "Send";
    public const string AuditEntity = "LowStockDigest";
}

public sealed class LowStockDigestService(IStockFlowDbContext db, IEmailSender email, IAuditWriter audit, IBusinessClock clock) : ILowStockDigestService
{
    public async Task<LowStockDigestResult> SendIfDueAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == CompanySetting.SingletonId, cancellationToken);
        var today = clock.Today;
        if (settings is null || !settings.LowStockDigestEnabled) return Skip("disabled", today);
        var recipients = SettingsCatalogs.SplitRecipients(settings.LowStockDigestRecipients);
        if (recipients.Count == 0) return Skip("no recipients", today);
        var now = TimeOnly.FromDateTime(clock.ToBusinessTime(clock.UtcNow));
        if (now < settings.LowStockDigestTime) return Skip("not yet time", today);
        var key = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (await db.AuditLogs.AnyAsync(a => a.EntityType == ILowStockDigestService.AuditEntity && a.EntityId == key, cancellationToken))
            return Skip("already sent today", today);

        var lines = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.Product!.IsActive && b.Warehouse!.IsActive && b.Product.MinimumStock > 0 && b.QuantityOnHand - b.QuantityReserved < b.Product.MinimumStock)
            .OrderBy(b => b.Warehouse!.Name).ThenBy(b => b.Product!.Sku)
            .Select(b => new LowStockDigestLine(b.Product!.Sku, b.Product.Name, b.Warehouse!.Name, b.QuantityOnHand - b.QuantityReserved, b.Product.MinimumStock))
            .ToListAsync(cancellationToken);

        // Mark the day first (insert-only audit row), so a crash after sending cannot cause a second digest.
        audit.Write(ILowStockDigestService.AuditAction, ILowStockDigestService.AuditEntity, key,
            $"Low-stock digest sent to {recipients.Count} recipient(s): {lines.Count} item(s) below minimum");
        await db.SaveChangesAsync(cancellationToken);

        var company = string.IsNullOrWhiteSpace(settings.CompanyName) ? "StockFlow" : settings.CompanyName;
        var subject = lines.Count == 0 ? $"{company}: no items below minimum stock" : $"{company}: {lines.Count} item(s) below minimum stock";
        var body = Body(lines, today);
        foreach (var to in recipients) await email.SendAsync(to, subject, body, cancellationToken);
        return new LowStockDigestResult(true, null, today, recipients, lines);
    }

    private static LowStockDigestResult Skip(string reason, DateOnly today) => new(false, reason, today, [], []);

    private static string Body(IReadOnlyList<LowStockDigestLine> lines, DateOnly date)
    {
        var culture = CultureInfo.GetCultureInfo("en-GB");
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"<p>Low stock on {date.ToString("d MMM yyyy", culture)}: products whose available quantity is below their minimum.</p>");
        if (lines.Count == 0) return sb.Append("<p>Nothing is below minimum today.</p>").ToString();
        sb.Append("<table cellpadding=\"4\" cellspacing=\"0\" border=\"1\"><thead><tr><th>Warehouse</th><th>SKU</th><th>Product</th><th>Available</th><th>Minimum</th><th>Shortfall</th></tr></thead><tbody>");
        foreach (var l in lines)
            sb.Append(CultureInfo.InvariantCulture,
                $"<tr><td>{WebUtility.HtmlEncode(l.Warehouse)}</td><td>{WebUtility.HtmlEncode(l.Sku)}</td><td>{WebUtility.HtmlEncode(l.Product)}</td><td align=\"right\">{l.Available.ToString("#,0.####", culture)}</td><td align=\"right\">{l.Minimum.ToString("#,0.####", culture)}</td><td align=\"right\">{(l.Minimum - l.Available).ToString("#,0.####", culture)}</td></tr>");
        return sb.Append("</tbody></table>").ToString();
    }
}
