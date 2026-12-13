using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Domain.Setup;

namespace StockFlow.Application.Settings;

public sealed record CompanySettingDto(
    string CompanyName,
    string CurrencyCode,
    string BusinessTimeZone,
    decimal PoApprovalThreshold,
    decimal AdjustmentApprovalThreshold,
    decimal ReceiptTolerancePercent,
    decimal DefaultTaxRatePercent,
    bool LowStockDigestEnabled,
    TimeOnly LowStockDigestTime,
    string? LowStockDigestRecipients,
    string? LogoBlobPath,
    byte[] RowVersion);

/// <summary>Company settings (read side; any signed-in user). The Settings screen adds the write side later.</summary>
public interface ISettingsService
{
    Task<CompanySettingDto> GetAsync(CancellationToken cancellationToken = default);
}

public sealed class SettingsService(IStockFlowDbContext db) : ISettingsService
{
    private CompanySettingDto? _cached;

    public async Task<CompanySettingDto> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is not null) return _cached;
        var s = await db.CompanySettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == CompanySetting.SingletonId, cancellationToken)
                ?? new CompanySetting { CompanyName = "StockFlow" };
        return _cached = ToDto(s);
    }

    public static CompanySettingDto ToDto(CompanySetting s) => new(
        s.CompanyName, s.CurrencyCode.Trim(), s.BusinessTimeZone, s.PoApprovalThreshold, s.AdjustmentApprovalThreshold,
        s.ReceiptTolerancePercent, s.DefaultTaxRatePercent, s.LowStockDigestEnabled, s.LowStockDigestTime,
        s.LowStockDigestRecipients, s.LogoBlobPath, s.RowVersion);
}
