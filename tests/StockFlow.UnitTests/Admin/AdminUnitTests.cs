using System.Text;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Application.Reports;
using StockFlow.Application.Reports.Definitions;
using StockFlow.Application.Settings;

namespace StockFlow.UnitTests.Admin;

public class PasswordPolicyTests
{
    [Theory]
    [InlineData("password")]
    [InlineData("Password123")]
    [InlineData("QWERTY12345")]
    [InlineData("Welcome2026")]
    public void SEC01_common_passwords_are_recognised_case_insensitively(string password) => Assert.True(PasswordPolicy.IsCommon(password));

    [Fact]
    public void SEC01_list_has_at_least_10000_entries_and_the_demo_password_is_not_in_it()
    {
        Assert.True(PasswordPolicy.CommonPasswordCount >= 10_000);
        Assert.False(PasswordPolicy.IsCommon("StockFlow!2026"));
    }

    [Theory]
    [InlineData("Short1A", "at least 10 characters")]
    [InlineData("alllowercase1", "an upper-case letter")]
    [InlineData("ALLUPPERCASE1", "a lower-case letter")]
    [InlineData("NoDigitsHere", "a digit")]
    public void SEC01_policy_names_the_missing_rule(string password, string rule) => Assert.Contains(rule, Assert.Single(PasswordPolicy.Problems(password)));

    [Fact]
    public void SEC01_common_password_that_meets_the_rules_is_still_refused() =>
        Assert.Equal(PasswordPolicy.CommonPasswordMessage, Assert.Single(PasswordPolicy.Problems("Password123")));

    [Fact]
    public void SEC01_strong_uncommon_password_passes() => Assert.Empty(PasswordPolicy.Problems("Brisk-Harbour-42"));
}

public class ResetLinkTokenTests
{
    [Fact]
    public void SEC04_link_token_round_trips_user_and_identity_token()
    {
        var id = Guid.NewGuid();
        var token = ResetLinkToken.Compose(id, "CfDJ8+/abc==");

        Assert.DoesNotContain('+', token);
        Assert.DoesNotContain('/', token);
        Assert.True(ResetLinkToken.TryParse(token, out var parsedId, out var identityToken));
        Assert.Equal(id, parsedId);
        Assert.Equal("CfDJ8+/abc==", identityToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("0123.***")]
    public void SEC04_malformed_link_tokens_are_rejected(string? token) => Assert.False(ResetLinkToken.TryParse(token, out _, out _));

    [Fact]
    public void SEC03_MFA_is_required_only_for_System_Administrators()
    {
        Assert.True(MfaPolicy.IsRequiredFor(["Viewer", "System Administrator"]));
        Assert.False(MfaPolicy.IsRequiredFor(["Inventory Manager"]));
    }
}

public class ReportFrameworkTests
{
    private sealed class FixedClock : IBusinessClock
    {
        public DateTime UtcNow => new(2026, 5, 4, 10, 0, 0, DateTimeKind.Utc);
        public TimeZoneInfo TimeZone => TimeZoneInfo.Utc;
        public DateOnly Today => DateOnly.FromDateTime(UtcNow);
        public DateTime ToBusinessTime(DateTime utc) => utc;
        public DateOnly ToBusinessDate(DateTime utc) => DateOnly.FromDateTime(utc);
        public DateTime StartOfBusinessDayUtc(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    }

    private static ReportResult Result(params object?[][] rows) => new(
        [new("sku", "SKU"), new("value", "Value", ReportColumnType.Money)],
        rows.Select(r => new ReportRow(r)).ToList(), rows.Length, false);

    [Fact]
    public void Screen_shows_the_first_1000_rows_but_totals_cover_every_row()
    {
        var report = new StockValuationReport();
        var full = Enumerable.Range(1, 1500)
            .Select(i => new ReportRow(["W", "C", $"SKU{i}", "P", 1m, 1m, 2m])).ToList();

        var shaped = ReportService.Shape(report, full, IReportService.ScreenRowLimit);

        Assert.True(shaped.Truncated);
        Assert.Equal(1500, shaped.TotalRowCount);
        Assert.Equal(1000, shaped.Rows.Count(r => r.Kind == ReportRowKind.Data));
        var total = shaped.Rows.Single(r => r.Kind == ReportRowKind.Total);
        Assert.Equal(3000m, total.Values[6]);
    }

    [Fact]
    public void Export_cap_is_100000_rows()
    {
        TabularExport.EnsureWithinCap(100_000);
        var error = Assert.Throws<AppException>(() => TabularExport.EnsureWithinCap(100_001));
        Assert.Equal(TabularExport.CapMessage, error.Errors.Single().Detail);
    }

    [Fact]
    public void Csv_is_utf8_with_invariant_numbers_and_neutralises_formulas()
    {
        var csv = TabularExport.Csv(Result(["=HYPERLINK(\"x\")", 1234.5m], ["A,B", null]), new FixedClock());
        Assert.Equal([0xEF, 0xBB, 0xBF], csv[..3]);
        var text = Encoding.UTF8.GetString(csv[3..]);
        Assert.Contains("SKU,Value", text);
        Assert.Contains("'=HYPERLINK", text);
        Assert.Contains("1234.50", text);
        Assert.Contains("\"A,B\"", text);
    }

    [Fact]
    public void Xlsx_is_a_workbook() =>
        Assert.Equal("PK"u8.ToArray(), TabularExport.Xlsx(Result(["A", 1m]), "Test", new FixedClock())[..2]);

    [Fact]
    public void Report_filter_reads_query_values()
    {
        var filter = ReportFilter.FromQuery([new("warehouseId", "3"), new("from", "2026-05-01"), new("to", "bad"), new("status", "Posted")]);
        Assert.Equal(3, filter.WarehouseId);
        Assert.Equal(new DateOnly(2026, 5, 1), filter.From);
        Assert.Null(filter.To);
        Assert.Equal(StockFlow.Domain.Enums.AdjustmentStatus.Posted, filter.GetEnum<StockFlow.Domain.Enums.AdjustmentStatus>("status"));
    }

    [Fact]
    public void Report_codes_are_unique_R01_to_R11()
    {
        var codes = typeof(IReport).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IReport).IsAssignableFrom(t))
            .Select(t => ((IReport)Activator.CreateInstance(t)!).Code).Order().ToList();
        Assert.Equal(Enumerable.Range(1, 11).Select(i => $"R{i:00}"), codes);
    }
}

public class SettingsTests
{
    private static SettingsDto Settings() => new("Acme", null, "USD", "UTC", 1000m, 500m, 5m, 10m, false, new TimeOnly(7, 0), null, false, [1]);

    [Fact]
    public void Diff_lists_one_entry_per_changed_value_with_before_and_after()
    {
        var changes = SettingsDiff.Compute(Settings(), Settings() with { CompanyName = "Acme Ltd", PoApprovalThreshold = 2000m });
        Assert.Equal(2, changes.Count);
        var name = changes.Single(c => c.Field == "CompanyName");
        Assert.Equal("Acme", name.Before);
        Assert.Equal("Acme Ltd", name.After);
    }

    [Fact]
    public void Recipients_are_normalised_and_invalid_addresses_reported()
    {
        Assert.Equal("a@x.com; b@y.org", SettingsCatalogs.NormalizeRecipients(" a@x.com; b@y.org ,a@x.com", out var bad));
        Assert.Null(bad);
        SettingsCatalogs.NormalizeRecipients("ok@x.com, nope", out bad);
        Assert.Equal("nope", bad);
    }

    [Fact]
    public void Currency_and_time_zone_catalogues_use_ISO_and_IANA_codes()
    {
        Assert.True(SettingsCatalogs.IsCurrency("EUR"));
        Assert.False(SettingsCatalogs.IsCurrency("XYZ1"));
        Assert.True(SettingsCatalogs.IsTimeZone("Europe/Berlin"));
        Assert.True(SettingsCatalogs.IsTimeZone("UTC"));
    }
}
