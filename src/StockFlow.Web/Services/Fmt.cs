using System.Globalization;
using StockFlow.Application.Common;

namespace StockFlow.Web.Services;

/// <summary>
/// UI formatting (UI spec "Formatting"): quantities without trailing zeros, money with 2 decimals, dates as
/// "13 Dec 2026", times in the business time zone. Numbers are right-aligned with the CSS class "sf-num".
/// </summary>
public static class Fmt
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");

    public static string Qty(decimal value) => value.ToString("#,0.####", Culture);
    public static string Qty(decimal? value) => value is { } v ? Qty(v) : "";

    /// <summary>Signed quantity for ledgers: "+500", "−120".</summary>
    public static string SignedQty(decimal value) => value > 0 ? "+" + Qty(value) : value < 0 ? "−" + Qty(-value) : "0";

    public static string Money(decimal value) => value.ToString("#,0.00", Culture);
    public static string Money(decimal? value) => value is { } v ? Money(v) : "";

    /// <summary>Unit prices/costs: up to 4 decimals, at least 2.</summary>
    public static string Price(decimal value) => value.ToString("#,0.00##", Culture);
    public static string Price(decimal? value) => value is { } v ? Price(v) : "";

    public static string Percent(decimal value) => value.ToString("0.##", Culture) + " %";

    public static string Date(DateOnly value) => value.ToString("d MMM yyyy", Culture);
    public static string Date(DateOnly? value) => value is { } v ? Date(v) : "";

    /// <summary>Business date of a UTC instant.</summary>
    public static string Date(DateTime utc, IBusinessClock clock) => Date(clock.ToBusinessDate(utc));
    public static string Date(DateTime? utc, IBusinessClock clock) => utc is { } v ? Date(v, clock) : "";

    /// <summary>"13 Dec 2026 09:42" in the business time zone.</summary>
    public static string DateTime(DateTime utc, IBusinessClock clock) => clock.ToBusinessTime(utc).ToString("d MMM yyyy HH:mm", Culture);
    public static string DateTime(DateTime? utc, IBusinessClock clock) => utc is { } v ? DateTime(v, clock) : "";

    /// <summary>"09:42" today, "Yesterday", or the date (dashboard style).</summary>
    public static string Relative(DateTime utc, IBusinessClock clock)
    {
        var local = clock.ToBusinessTime(utc);
        var today = clock.Today;
        var date = DateOnly.FromDateTime(local);
        if (date == today) return local.ToString("HH:mm", Culture);
        if (date == today.AddDays(-1)) return "Yesterday";
        return Date(date);
    }
}
