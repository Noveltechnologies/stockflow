using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Setup;

namespace StockFlow.Application.Settings;

/// <summary>Company logo files (U4: CompanySetting.LogoBlobPath). Implemented on the file system in Infrastructure.</summary>
public interface ILogoStorage
{
    /// <summary>Stores a new logo file and returns its relative path (e.g. "logos/logo-….png").</summary>
    Task<string> SaveAsync(byte[] content, string extension, CancellationToken cancellationToken = default);

    /// <summary>True when the path is a stored logo.</summary>
    bool Exists(string path);

    /// <summary>Contents and content type of a stored logo, or null.</summary>
    Task<(byte[] Content, string ContentType)?> ReadAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>S-45 edit model (GET /settings with Settings.Manage).</summary>
public sealed record SettingsDto(
    string CompanyName,
    string? LogoBlobPath,
    string CurrencyCode,
    string BusinessTimeZone,
    decimal PoApprovalThreshold,
    decimal AdjustmentApprovalThreshold,
    decimal ReceiptTolerancePercent,
    decimal DefaultTaxRatePercent,
    bool LowStockDigestEnabled,
    TimeOnly LowStockDigestTime,
    string? LowStockDigestRecipients,
    bool RegionalLocked,
    byte[] RowVersion);

/// <summary>PUT /settings body: every field (one Save for the page), with the row version read.</summary>
public sealed record SettingsSaveRequest(
    string CompanyName,
    string? LogoBlobPath,
    string CurrencyCode,
    string BusinessTimeZone,
    decimal PoApprovalThreshold,
    decimal AdjustmentApprovalThreshold,
    decimal ReceiptTolerancePercent,
    decimal DefaultTaxRatePercent,
    bool LowStockDigestEnabled,
    TimeOnly LowStockDigestTime,
    string? LowStockDigestRecipients,
    byte[] RowVersion);

public sealed record SettingChangeDto(string Field, string Label, string? Before, string? After);

public sealed record SettingsUpdateResult(SettingsDto Settings, IReadOnlyList<SettingChangeDto> Changes);

public sealed record OptionDto(string Value, string Label);

public sealed record SettingsOptionsDto(IReadOnlyList<OptionDto> Currencies, IReadOnlyList<OptionDto> TimeZones);

/// <summary>Settings screen write side (S-45, M2-08). Every changed value is audited separately (AUD-01/02).</summary>
public interface ISettingsAdminService
{
    Task<SettingsDto> GetAsync(CancellationToken cancellationToken = default);
    SettingsOptionsDto GetOptions();
    Task<SettingsUpdateResult> UpdateAsync(SettingsSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>Validates and stores a logo (PNG or SVG, ≤ 500 KB); returns the path to send in the next Save.</summary>
    Task<string> UploadLogoAsync(byte[] content, string fileName, CancellationToken cancellationToken = default);

    /// <summary>The current logo for the shell and PDFs (any caller, also anonymous: the sign-in page shows it).</summary>
    Task<(byte[] Content, string ContentType)?> GetLogoAsync(CancellationToken cancellationToken = default);

    public const int MaxLogoBytes = 500 * 1024;
    public const string RegionalLockedMessage = "Currency and time zone can't change after the first stock posting.";
}

public sealed class SettingsAdminService(
    IStockFlowDbContext db, IAuthorizationGuard guard, IAuditWriter audit, ILogoStorage logos) : ISettingsAdminService
{
    public async Task<SettingsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SettingsManage);
        var s = await LoadAsync(tracking: false, cancellationToken);
        return ToDto(s, await RegionalLockedAsync(cancellationToken));
    }

    public SettingsOptionsDto GetOptions() => new(SettingsCatalogs.Currencies, SettingsCatalogs.TimeZones);

    public async Task<SettingsUpdateResult> UpdateAsync(SettingsSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SettingsManage);
        var s = await LoadAsync(tracking: true, cancellationToken);
        var locked = await RegionalLockedAsync(cancellationToken);
        var recipients = SettingsCatalogs.NormalizeRecipients(request.LowStockDigestRecipients, out var badRecipient);
        var currency = (request.CurrencyCode ?? "").Trim().ToUpperInvariant();
        var zone = (request.BusinessTimeZone ?? "").Trim();
        var logo = string.IsNullOrWhiteSpace(request.LogoBlobPath) ? null : request.LogoBlobPath.Trim();

        var v = new ValidationBuilder()
            .Required(request.CompanyName, "companyName", "Company name", 200)
            .When(currency != s.CurrencyCode.Trim() && locked, "currencyCode", ISettingsAdminService.RegionalLockedMessage)
            .When(zone != s.BusinessTimeZone && locked, "businessTimeZone", ISettingsAdminService.RegionalLockedMessage)
            .When(!SettingsCatalogs.IsCurrency(currency), "currencyCode", "Choose a currency from the list.")
            .When(!SettingsCatalogs.IsTimeZone(zone), "businessTimeZone", "Choose a time zone from the list.")
            .When(request.PoApprovalThreshold < 0, "poApprovalThreshold", "The threshold can't be negative.")
            .When(request.AdjustmentApprovalThreshold < 0, "adjustmentApprovalThreshold", "The threshold can't be negative.")
            .When(decimal.Round(request.PoApprovalThreshold, 2) != request.PoApprovalThreshold, "poApprovalThreshold", "Use at most 2 decimals.")
            .When(decimal.Round(request.AdjustmentApprovalThreshold, 2) != request.AdjustmentApprovalThreshold, "adjustmentApprovalThreshold", "Use at most 2 decimals.")
            .When(request.ReceiptTolerancePercent is < 0 or > 50, "receiptTolerancePercent", "Receipt tolerance must be between 0 and 50 %.")
            .Percent(request.DefaultTaxRatePercent, "defaultTaxRatePercent", "Default tax rate")
            .When(decimal.Round(request.ReceiptTolerancePercent, 2) != request.ReceiptTolerancePercent, "receiptTolerancePercent", "Use at most 2 decimals.")
            .When(decimal.Round(request.DefaultTaxRatePercent, 2) != request.DefaultTaxRatePercent, "defaultTaxRatePercent", "Use at most 2 decimals.")
            .When(badRecipient is not null, "lowStockDigestRecipients", $"'{badRecipient}' is not a valid email address.")
            .When(recipients is { Length: > 1000 }, "lowStockDigestRecipients", "Recipients can be at most 1000 characters.")
            .When(request.LowStockDigestEnabled && string.IsNullOrEmpty(recipients) && badRecipient is null, "lowStockDigestRecipients", "Add at least one recipient for the daily digest.")
            .When(logo is not null && logo != s.LogoBlobPath && !logos.Exists(logo), "logoBlobPath", "Upload the logo again.");
        v.ThrowIfAny();

        db.SetOriginalRowVersion(s, request.RowVersion);
        var before = ToDto(s, locked);
        s.CompanyName = request.CompanyName.Trim();
        s.LogoBlobPath = logo;
        s.CurrencyCode = currency;
        s.BusinessTimeZone = zone;
        s.PoApprovalThreshold = request.PoApprovalThreshold;
        s.AdjustmentApprovalThreshold = request.AdjustmentApprovalThreshold;
        s.ReceiptTolerancePercent = request.ReceiptTolerancePercent;
        s.DefaultTaxRatePercent = request.DefaultTaxRatePercent;
        s.LowStockDigestEnabled = request.LowStockDigestEnabled;
        s.LowStockDigestTime = new TimeOnly(request.LowStockDigestTime.Hour, request.LowStockDigestTime.Minute);
        s.LowStockDigestRecipients = string.IsNullOrEmpty(recipients) ? null : recipients;
        var after = ToDto(s, locked);

        var changes = SettingsDiff.Compute(before, after);
        foreach (var c in changes)
            audit.Write(AuditActions.SettingChange, "CompanySetting", CompanySetting.SingletonId.ToString(CultureInfo.InvariantCulture),
                $"{c.Label} changed", new Dictionary<string, FieldChange> { [c.Field] = new(c.Before, c.After) });
        await db.SaveChangesAsync(cancellationToken);
        return new SettingsUpdateResult(ToDto(s, locked), changes);
    }

    public async Task<string> UploadLogoAsync(byte[] content, string fileName, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SettingsManage);
        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (content.Length == 0) throw AppException.Validation("logo", "The file is empty.");
        if (content.Length > ISettingsAdminService.MaxLogoBytes) throw AppException.Validation("logo", "The logo can be at most 500 KB.");
        if (extension == ".png")
        {
            byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            if (content.Length < 8 || !content.AsSpan(0, 8).SequenceEqual(signature)) throw AppException.Validation("logo", "The file is not a valid PNG image.");
        }
        else if (extension == ".svg")
        {
            var text = Encoding.UTF8.GetString(content);
            if (!text.Contains("<svg", StringComparison.OrdinalIgnoreCase)) throw AppException.Validation("logo", "The file is not a valid SVG image.");
            // No active content: scripts, event handlers, external references.
            if (System.Text.RegularExpressions.Regex.IsMatch(text, @"<\s*script|<\s*foreignObject|\son[a-z]+\s*=|javascript:|<!ENTITY", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw AppException.Validation("logo", "The SVG contains scripts or active content, which are not allowed.");
        }
        else
        {
            throw AppException.Validation("logo", "Upload a PNG or SVG file.");
        }
        return await logos.SaveAsync(content, extension, cancellationToken);
    }

    public async Task<(byte[] Content, string ContentType)?> GetLogoAsync(CancellationToken cancellationToken = default)
    {
        var path = await db.CompanySettings.AsNoTracking().Select(s => s.LogoBlobPath).FirstOrDefaultAsync(cancellationToken);
        return string.IsNullOrEmpty(path) ? null : await logos.ReadAsync(path, cancellationToken);
    }

    private async Task<CompanySetting> LoadAsync(bool tracking, CancellationToken cancellationToken)
    {
        var query = tracking ? db.CompanySettings : db.CompanySettings.AsNoTracking();
        return await query.FirstOrDefaultAsync(x => x.Id == CompanySetting.SingletonId, cancellationToken) ?? throw AppException.NotFound("Company settings");
    }

    /// <summary>Currency and time zone lock once any stock posting exists (spec assumptions, S-45).</summary>
    private Task<bool> RegionalLockedAsync(CancellationToken cancellationToken) => db.StockPostings.AnyAsync(cancellationToken);

    private static SettingsDto ToDto(CompanySetting s, bool locked) => new(
        s.CompanyName, s.LogoBlobPath, s.CurrencyCode.Trim(), s.BusinessTimeZone, s.PoApprovalThreshold, s.AdjustmentApprovalThreshold,
        s.ReceiptTolerancePercent, s.DefaultTaxRatePercent, s.LowStockDigestEnabled, s.LowStockDigestTime, s.LowStockDigestRecipients,
        locked, s.RowVersion);
}

/// <summary>Field-by-field differences of two settings snapshots, with UI labels (S-45 confirmation and audit).</summary>
public static class SettingsDiff
{
    private static readonly (string Field, string Label, Func<SettingsDto, string?> Value)[] Fields =
    [
        ("CompanyName", "Company name", s => s.CompanyName),
        ("LogoBlobPath", "Logo", s => s.LogoBlobPath),
        ("CurrencyCode", "Currency", s => s.CurrencyCode),
        ("BusinessTimeZone", "Business time zone", s => s.BusinessTimeZone),
        ("PoApprovalThreshold", "PO approval threshold", s => s.PoApprovalThreshold.ToString("0.00", CultureInfo.InvariantCulture)),
        ("AdjustmentApprovalThreshold", "Adjustment increase approval threshold", s => s.AdjustmentApprovalThreshold.ToString("0.00", CultureInfo.InvariantCulture)),
        ("ReceiptTolerancePercent", "Receipt tolerance %", s => s.ReceiptTolerancePercent.ToString("0.##", CultureInfo.InvariantCulture)),
        ("DefaultTaxRatePercent", "Default tax rate %", s => s.DefaultTaxRatePercent.ToString("0.##", CultureInfo.InvariantCulture)),
        ("LowStockDigestEnabled", "Daily low-stock digest", s => s.LowStockDigestEnabled ? "On" : "Off"),
        ("LowStockDigestTime", "Digest send time", s => s.LowStockDigestTime.ToString("HH:mm", CultureInfo.InvariantCulture)),
        ("LowStockDigestRecipients", "Digest recipients", s => string.IsNullOrWhiteSpace(s.LowStockDigestRecipients) ? null : s.LowStockDigestRecipients),
    ];

    public static IReadOnlyList<SettingChangeDto> Compute(SettingsDto before, SettingsDto after) =>
        Fields.Select(f => (f, b: f.Value(before), a: f.Value(after)))
            .Where(x => !string.Equals(x.b, x.a, StringComparison.Ordinal))
            .Select(x => new SettingChangeDto(x.f.Field, x.f.Label, x.b, x.a))
            .ToList();
}

/// <summary>Option lists for the Regional section: ISO 4217 currencies and IANA time zones.</summary>
public static class SettingsCatalogs
{
    private static readonly Lazy<IReadOnlyList<OptionDto>> CurrencyList = new(() =>
        CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(c => { try { return new RegionInfo(c.Name); } catch (ArgumentException) { return null; } })
            .Where(r => r is not null && r.ISOCurrencySymbol.Length == 3 && r.ISOCurrencySymbol.All(char.IsAsciiLetterUpper))
            .GroupBy(r => r!.ISOCurrencySymbol)
            .Select(g => new OptionDto(g.Key, $"{g.Key} · {g.First()!.CurrencyEnglishName}"))
            .OrderBy(o => o.Value, StringComparer.Ordinal)
            .ToList());

    private static readonly Lazy<IReadOnlyList<OptionDto>> TimeZoneList = new(() =>
    {
        var ids = new SortedSet<string>(StringComparer.Ordinal) { "UTC" };
        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            if (zone.HasIanaId) ids.Add(zone.Id);
            else if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana)) ids.Add(iana);
        }
        return ids.Where(i => i == "UTC" || i.Contains('/')).Select(i => new OptionDto(i, i.Replace('_', ' '))).ToList();
    });

    public static IReadOnlyList<OptionDto> Currencies => CurrencyList.Value;

    public static IReadOnlyList<OptionDto> TimeZones => TimeZoneList.Value;

    public static bool IsCurrency(string? code) => code is { Length: 3 } && Currencies.Any(c => c.Value == code);

    /// <summary>An IANA zone id the runtime can resolve.</summary>
    public static bool IsTimeZone(string? id) =>
        !string.IsNullOrWhiteSpace(id) && (id == "UTC" || id.Contains('/')) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out _);

    /// <summary>Splits on ; , or new lines, trims, validates; returns "a@x.com; b@y.com" or null.</summary>
    public static string? NormalizeRecipients(string? raw, out string? invalid)
    {
        invalid = null;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var list = new List<string>();
        foreach (var part in raw.Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!System.Net.Mail.MailAddress.TryCreate(part, out var address) || address.Address != part || !part.Contains('.'))
            {
                invalid = part;
                return null;
            }
            if (!list.Contains(part, StringComparer.OrdinalIgnoreCase)) list.Add(part);
        }
        return list.Count == 0 ? null : string.Join("; ", list);
    }

    public static IReadOnlyList<string> SplitRecipients(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? [] : stored.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
