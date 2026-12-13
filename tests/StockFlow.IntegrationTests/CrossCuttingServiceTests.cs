using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Idempotency;
using StockFlow.Application.Numbering;
using StockFlow.Domain.Enums;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests;

[Collection(WebCollection.Name)]
public class CrossCuttingServiceTests(StockFlowWebFactory factory)
{
    [Fact]
    public async Task Document_numbers_are_sequential_per_type_and_year_in_PREFIX_YYYY_NNNNN_format()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var numbers = scope.ServiceProvider.GetRequiredService<IDocumentNumberService>();
        var year = DateTime.UtcNow.Year; // business time zone is UTC in the seed

        var first = await numbers.NextAsync(DocumentType.TRF);
        var second = await numbers.NextAsync(DocumentType.TRF);
        var other = await numbers.NextAsync(DocumentType.ADJ);

        Assert.Matches(@"^TRF-\d{4}-\d{5}$", first);
        Assert.Equal($"TRF-{year}-{int.Parse(first[^5..]) + 1:00000}", second);
        Assert.StartsWith($"ADJ-{year}-", other);
    }

    [Fact]
    public async Task Concurrent_numbering_never_hands_out_duplicates()
    {
        var tasks = Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var scope = await factory.ScopeForAsync(Users.Admin);
            return await scope.ServiceProvider.GetRequiredService<IDocumentNumberService>().NextAsync(DocumentType.GRN);
        });

        var numbers = await Task.WhenAll(tasks);

        Assert.Equal(20, numbers.Distinct().Count());
    }

    [Fact]
    public async Task Idempotency_replays_same_request_and_rejects_mismatches()
    {
        var key = Guid.NewGuid();
        const string endpoint = "POST /api/v1/test";
        var hash = IdempotencyService.ComputeHash("{\"a\":1}");

        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var service = scope.ServiceProvider.GetRequiredService<IIdempotencyService>();
            Assert.Null(await service.TryGetAsync(key, endpoint, hash));
            service.Save(key, endpoint, hash, 200, new { id = 7 });
            await factory.Db(scope).SaveChangesAsync();
        }

        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var service = scope.ServiceProvider.GetRequiredService<IIdempotencyService>();
            var replay = await service.TryGetAsync(key, endpoint, hash);
            Assert.NotNull(replay);
            Assert.Equal(200, replay.StatusCode);

            var otherBody = await Assert.ThrowsAsync<AppException>(() => service.TryGetAsync(key, endpoint, IdempotencyService.ComputeHash("{\"a\":2}")));
            Assert.Equal("idempotency_mismatch", otherBody.Code);
            Assert.Equal(422, otherBody.StatusCode);

            var otherEndpoint = await Assert.ThrowsAsync<AppException>(() => service.TryGetAsync(key, "POST /api/v1/other", hash));
            Assert.Equal("idempotency_mismatch", otherEndpoint.Code);
        }

        await using (var scope = await factory.ScopeForAsync(Users.Admin))
        {
            var otherUser = await Assert.ThrowsAsync<AppException>(() =>
                scope.ServiceProvider.GetRequiredService<IIdempotencyService>().TryGetAsync(key, endpoint, hash));
            Assert.Equal("idempotency_mismatch", otherUser.Code);
        }
    }

    [Fact]
    public async Task Audit_writer_records_user_action_and_changes_and_rows_are_immutable()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var entityId = Guid.NewGuid().ToString("N");

        scope.ServiceProvider.GetRequiredService<IAuditWriter>()
            .Write("Update", "Product", entityId, "Price changed", new Dictionary<string, FieldChange> { ["price"] = new("1.00", "2.00") });
        await db.SaveChangesAsync();

        var row = await db.AuditLogs.SingleAsync(a => a.EntityId == entityId);
        var admin = await db.Users.SingleAsync(u => u.Email == Users.Admin);
        Assert.Equal(admin.Id, row.UserId);
        Assert.Equal("Update", row.Action);
        Assert.Contains("price", row.ChangesJson);
        Assert.Equal(DateTimeKind.Utc, row.OccurredAt.Kind);

        row.Summary = "tampered";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Concurrent_service_calls_from_one_caller_scope_do_not_share_a_DbContext()
    {
        // A Blazor circuit is one DI scope: layout, nav and page load at the same time.
        await using var circuit = await factory.ScopeForAsync(Users.Inventory, operation: false);
        var sp = circuit.ServiceProvider;

        var calls = Enumerable.Range(0, 10).SelectMany(_ => new Task[]
        {
            sp.GetRequiredService<StockFlow.Application.Navigation.INavBadgeService>().GetCountsAsync(),
            sp.GetRequiredService<StockFlow.Application.Settings.ISettingsService>().GetAsync(),
            sp.GetRequiredService<StockFlow.Application.Account.IProfileService>().GetMeAsync(),
            sp.GetRequiredService<StockFlow.Application.Lookups.IWarehouseLookupService>().GetActiveInScopeAsync(),
        });

        await Task.WhenAll(calls); // threw "A second operation was started on this context" before operation scopes
        var me = await sp.GetRequiredService<StockFlow.Application.Account.IProfileService>().GetMeAsync();
        Assert.Equal("Priya Nair", me.FullName);
    }

    [Fact]
    public async Task Entity_history_is_returned_in_chronological_order()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var writer = scope.ServiceProvider.GetRequiredService<IAuditWriter>();
        var entityId = Guid.NewGuid().ToString("N");
        writer.Write("Create", "Supplier", entityId, "Created");
        await db.SaveChangesAsync();
        writer.Write("Update", "Supplier", entityId, "Renamed");
        await db.SaveChangesAsync();

        var history = await scope.ServiceProvider.GetRequiredService<IAuditQueryService>().GetEntityHistoryAsync("Supplier", entityId);

        Assert.Equal(["Created", "Renamed"], history.Select(h => h.Summary));
    }
}
