using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Settings;
using StockFlow.Application.Transfers.Contracts;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.IntegrationTests.Infrastructure;
using StockFlow.IntegrationTests.Inventory;

namespace StockFlow.IntegrationTests.StockDocs;

/// <summary>
/// Stock document tests get their own database: they post a lot of stock and create documents in every status,
/// which must not leak into the shared "web" collection.
/// </summary>
[CollectionDefinition(Name)]
public sealed class StockDocsCollection : ICollectionFixture<StockFlowWebFactory>
{
    public const string Name = "stockdocs";
}

/// <summary>Arrange/act helpers: every call runs as the given seeded user in its own operation scope (like a page call).</summary>
internal sealed class StockDocsKit(StockFlowWebFactory factory)
{
    public StockTestData Data { get; } = new(factory);

    public async Task<T> Adjustments<T>(string user, Func<IStockAdjustmentService, Task<T>> action)
    {
        await using var scope = await factory.ScopeForAsync(user);
        return await action(scope.ServiceProvider.GetRequiredService<IStockAdjustmentService>());
    }

    public async Task Adjustments(string user, Func<IStockAdjustmentService, Task> action)
    {
        await using var scope = await factory.ScopeForAsync(user);
        await action(scope.ServiceProvider.GetRequiredService<IStockAdjustmentService>());
    }

    public async Task<T> Transfers<T>(string user, Func<IStockTransferService, Task<T>> action)
    {
        await using var scope = await factory.ScopeForAsync(user);
        return await action(scope.ServiceProvider.GetRequiredService<IStockTransferService>());
    }

    public async Task<decimal> ThresholdAsync()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return (await scope.ServiceProvider.GetRequiredService<ISettingsService>().GetAsync()).AdjustmentApprovalThreshold;
    }

    public static async Task<string> CodeOf(Func<Task> action)
    {
        var ex = await Assert.ThrowsAnyAsync<DomainException>(action);
        return ex.Code;
    }

    public static async Task<DomainException> ErrorOf(Func<Task> action) => await Assert.ThrowsAnyAsync<DomainException>(action);

    public static AdjustmentSaveRequest Change(int warehouseId, AdjustmentReason reason, int productId, decimal change, decimal? unitCost = null, string? notes = null) => new()
    {
        WarehouseId = warehouseId, Reason = reason, Notes = notes,
        Lines = [new AdjustmentLineRequest { ProductId = productId, Mode = AdjustmentLineMode.Change, QuantityChange = change, UnitCost = unitCost }],
    };

    public static AdjustmentSaveRequest Counted(int warehouseId, int productId, decimal counted, AdjustmentReason reason = AdjustmentReason.CountCorrection) => new()
    {
        WarehouseId = warehouseId, Reason = reason,
        Lines = [new AdjustmentLineRequest { ProductId = productId, Mode = AdjustmentLineMode.Counted, CountedQuantity = counted }],
    };

    /// <summary>Creates and submits as <paramref name="user"/>; returns the result of submit.</summary>
    public async Task<AdjustmentDto> CreateAndSubmitAsync(string user, AdjustmentSaveRequest request)
    {
        var draft = await Adjustments(user, s => s.CreateAsync(request));
        return await Adjustments(user, s => s.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, Guid.NewGuid()));
    }

    /// <summary>Opening stock through the real adjustment service (Inventory Manager; posts without approval).</summary>
    public async Task<AdjustmentDto> OpeningStockAsync(int productId, int warehouseId, decimal quantity, decimal unitCost)
    {
        var result = await CreateAndSubmitAsync(Users.Inventory, Change(warehouseId, AdjustmentReason.OpeningStock, productId, quantity, unitCost));
        Assert.Equal(AdjustmentStatus.Posted, result.Status);
        return result;
    }

    /// <summary>A transfer created and submitted by <paramref name="requester"/> and approved by the Inventory Manager.</summary>
    public async Task<TransferDto> ApprovedTransferAsync(int sourceId, int destinationId, int productId, decimal quantity, string requester = Users.Warehouse)
    {
        var draft = await Transfers(requester, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = sourceId, DestinationWarehouseId = destinationId, Lines = [new TransferLineRequest(productId, quantity)],
        }));
        var submitted = await Transfers(requester, s => s.SubmitAsync(draft.StockTransferId, draft.RowVersion));
        return await Transfers(Users.Inventory, s => s.ApproveAsync(submitted.StockTransferId, submitted.RowVersion));
    }

    public async Task<decimal> OnHandAsync(int productId, int warehouseId) =>
        (await Data.BalanceAsync(productId, warehouseId))?.QuantityOnHand ?? 0;

    /// <summary>In transit for a product (BR-INV-11): dispatched quantity on transfers In Transit.</summary>
    public Task<decimal> InTransitAsync(int productId) => Data.QueryAsync(async db => await db.StockTransferItems
        .Where(i => i.ProductId == productId && db.StockTransfers.Any(t => t.StockTransferId == i.StockTransferId && t.Status == TransferStatus.InTransit))
        .SumAsync(i => (decimal?)i.QuantityDispatched) ?? 0);
}
