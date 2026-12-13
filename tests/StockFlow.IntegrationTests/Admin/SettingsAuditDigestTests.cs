using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Notifications;
using StockFlow.Application.Settings;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>Settings (S-45, M2-08), audit log (S-46, M2-07) and the low-stock digest (M8-04).</summary>
[Collection(WebCollection.Name)]
public class SettingsAuditDigestTests(StockFlowWebFactory factory)
{
    private static SettingsSaveRequest From(SettingsDto s) => new(s.CompanyName, s.LogoBlobPath, s.CurrencyCode, s.BusinessTimeZone, s.PoApprovalThreshold,
        s.AdjustmentApprovalThreshold, s.ReceiptTolerancePercent, s.DefaultTaxRatePercent, s.LowStockDigestEnabled, s.LowStockDigestTime,
        s.LowStockDigestRecipients, s.RowVersion);

    private async Task EnsureStockPostingAsync()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        if (await db.StockPostings.AnyAsync()) return;
        var adminId = (await db.Users.SingleAsync(u => u.Email == Users.Admin)).Id;
        db.StockPostings.Add(new StockPosting
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = Random.Shared.Next(1_000_000, int.MaxValue), IdempotencyKey = Guid.NewGuid(),
            PostedAt = DateTime.UtcNow, PostedBy = adminId,
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Currency_and_time_zone_lock_after_the_first_stock_posting_and_each_changed_value_is_audited()
    {
        await EnsureStockPostingAsync();
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsAdminService>();
        var original = await settings.GetAsync();
        Assert.True(original.RegionalLocked);

        var currency = await Assert.ThrowsAsync<AppException>(() => settings.UpdateAsync(From(original) with { CurrencyCode = original.CurrencyCode == "EUR" ? "USD" : "EUR" }));
        Assert.Contains(currency.Errors, e => e.Field == "currencyCode" && e.Detail == ISettingsAdminService.RegionalLockedMessage);
        var zone = await Assert.ThrowsAsync<AppException>(() => settings.UpdateAsync(From(original) with { BusinessTimeZone = "Europe/Berlin" }));
        Assert.Contains(zone.Errors, e => e.Field == "businessTimeZone");
        var tolerance = await Assert.ThrowsAsync<AppException>(() => settings.UpdateAsync(From(original) with { ReceiptTolerancePercent = 51 }));
        Assert.Contains(tolerance.Errors, e => e.Field == "receiptTolerancePercent");

        var result = await settings.UpdateAsync(From(original) with { CompanyName = original.CompanyName + " Ltd", PoApprovalThreshold = original.PoApprovalThreshold + 100 });
        try
        {
            Assert.Equal(2, result.Changes.Count);
            var rows = await factory.Db(scope).AuditLogs.Where(a => a.Action == AuditActions.SettingChange).OrderByDescending(a => a.AuditLogId).Take(2).ToListAsync();
            Assert.Contains(rows, r => r.ChangesJson!.Contains("companyName", StringComparison.OrdinalIgnoreCase) && r.ChangesJson.Contains(original.CompanyName + " Ltd"));
            Assert.All(rows, r => Assert.Contains("\"before\"", r.ChangesJson));

            var stale = await Assert.ThrowsAnyAsync<Exception>(() => settings.UpdateAsync(From(original) with { CompanyName = "Stale" }));
            Assert.Equal(StockFlow.Domain.Common.ErrorCodes.VersionConflict, StockFlow.Web.Services.ErrorMessages.CodeOf(stale));
        }
        finally
        {
            var now = await settings.GetAsync();
            await settings.UpdateAsync(From(original) with { RowVersion = now.RowVersion });
        }
    }

    [Fact]
    public async Task Settings_API_reads_for_any_user_and_writes_for_administrators()
    {
        var viewer = await (await factory.ClientFor(Users.Viewer).GetAsync("/api/v1/settings")).JsonAsync();
        Assert.True(viewer.GetProperty("data").TryGetProperty("currencyCode", out _));
        var admin = await (await factory.ClientFor(Users.Admin).GetAsync("/api/v1/settings")).JsonAsync();
        Assert.True(admin.GetProperty("data").TryGetProperty("rowVersion", out _));

        var svg = new ByteArrayContent("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray());
        var form = new MultipartFormDataContent { { svg, "file", "logo.svg" } };
        var upload = await factory.ClientFor(Users.Admin).PostAsync("/api/v1/settings/logo", form);
        Assert.Equal(HttpStatusCode.BadRequest, upload.StatusCode);
    }

    [Fact]
    public async Task Audit_log_lists_filters_shows_before_after_and_exports()
    {
        var (id, _) = await AdminTestKit.CreateUserAsync(factory, StockFlow.Application.Security.Roles.Viewer);
        var admin = factory.ClientFor(Users.Admin);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/v1/users/{id}/deactivate", new { })).StatusCode);

        var list = await (await admin.GetAsync($"/api/v1/audit-logs?entityType=ApplicationUser&entityId={id}&action=Deactivate")).JsonAsync();
        var row = Assert.Single(list.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.True(row.GetProperty("hasChanges").GetBoolean());

        var detail = await (await admin.GetAsync($"/api/v1/audit-logs/{row.GetProperty("auditLogId").GetInt64()}")).JsonAsync();
        Assert.Contains("IsActive", detail.GetProperty("data").GetProperty("changesJson").GetString());

        var old = await (await admin.GetAsync($"/api/v1/audit-logs?entityId={id}&from=2020-01-01&to=2020-01-31")).JsonAsync();
        Assert.Equal(0, old.GetProperty("data").GetProperty("totalCount").GetInt32());

        var csv = await admin.GetAsync($"/api/v1/audit-logs/export?format=csv&entityId={id}");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.Contains("Deactivate", text);
        var xlsx = await admin.GetAsync($"/api/v1/audit-logs/export?format=xlsx&entityId={id}");
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        Assert.Equal((byte)'P', (await xlsx.Content.ReadAsByteArrayAsync())[0]); // zip container
    }

    [Fact]
    public async Task Low_stock_digest_is_sent_once_per_day_when_enabled_and_due()
    {
        await using var adminScope = await factory.ScopeForAsync(Users.Admin);
        var settings = adminScope.ServiceProvider.GetRequiredService<ISettingsAdminService>();
        var original = await settings.GetAsync();
        try
        {
            await using (var system = await factory.ScopeForAsync(null))
            {
                var disabled = await system.ServiceProvider.GetRequiredService<ILowStockDigestService>().SendIfDueAsync();
                if (!original.LowStockDigestEnabled) Assert.Equal("disabled", disabled.SkippedBecause);
            }

            await settings.UpdateAsync(From(original) with
            {
                LowStockDigestEnabled = true, LowStockDigestTime = new TimeOnly(0, 0), LowStockDigestRecipients = "ops@test.local; buyer@test.local",
            });

            await using (var system = await factory.ScopeForAsync(null))
            {
                var digest = system.ServiceProvider.GetRequiredService<ILowStockDigestService>();
                var first = await digest.SendIfDueAsync();
                Assert.True(first.Sent);
                Assert.Equal(2, first.Recipients.Count);
                var second = await digest.SendIfDueAsync();
                Assert.False(second.Sent);
                Assert.Equal("already sent today", second.SkippedBecause);
            }
        }
        finally
        {
            var now = await settings.GetAsync();
            await settings.UpdateAsync(From(original) with { RowVersion = now.RowVersion });
        }
    }
}
