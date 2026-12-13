using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;

namespace StockFlow.Application.Common;

/// <summary>
/// UTC time plus the business time zone from CompanySetting (BR-GEN-01). Store UTC; show, filter and group by
/// business date. Use this instead of DateTime.Now/UtcNow everywhere.
/// </summary>
public interface IBusinessClock
{
    DateTime UtcNow { get; }
    TimeZoneInfo TimeZone { get; }
    /// <summary>Today's business date.</summary>
    DateOnly Today { get; }
    DateTime ToBusinessTime(DateTime utc);
    DateOnly ToBusinessDate(DateTime utc);
    /// <summary>UTC instant at which the business day starts (for date-range filters: [start(from), start(to + 1))).</summary>
    DateTime StartOfBusinessDayUtc(DateOnly date);
}

public sealed class BusinessClock(IStockFlowDbContext db, TimeProvider timeProvider) : IBusinessClock
{
    private TimeZoneInfo? _zone;

    public DateTime UtcNow => DateTime.SpecifyKind(Math3(timeProvider.GetUtcNow().UtcDateTime), DateTimeKind.Utc);

    public TimeZoneInfo TimeZone => _zone ??= Resolve(
        db.CompanySettings.AsNoTracking().Select(s => s.BusinessTimeZone).FirstOrDefault());

    public DateOnly Today => ToBusinessDate(UtcNow);

    public DateTime ToBusinessTime(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZone);

    public DateOnly ToBusinessDate(DateTime utc) => DateOnly.FromDateTime(ToBusinessTime(utc));

    public DateTime StartOfBusinessDayUtc(DateOnly date) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), TimeZone);

    /// <summary>Resolves an IANA (or Windows) id; unknown ids fall back to UTC.</summary>
    public static TimeZoneInfo Resolve(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    /// <summary>datetime2(3): keep millisecond precision so values round-trip unchanged.</summary>
    private static DateTime Math3(DateTime value) => new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}
