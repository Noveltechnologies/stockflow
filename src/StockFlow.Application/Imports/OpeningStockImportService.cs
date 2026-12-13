using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Application.MasterData;
using StockFlow.Application.Numbering;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;

namespace StockFlow.Application.Imports;

/// <summary>
/// Opening-stock import (M3-09, BR-ADJ-06, BR-GEN-07): dry-run validation of every row, and the commit, which creates
/// one Opening Stock adjustment per warehouse and posts each through the posting engine — all or nothing, in one
/// transaction (the import wizard's, or its own when called directly).
/// </summary>
public sealed class OpeningStockImportService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IDocumentNumberService numbers,
    IBusinessClock clock,
    IPostingService posting) : IOpeningStockImporter
{
    public const string AdjustmentEntityType = "StockAdjustment";

    public bool CommitAvailable => true;

    public async Task<IReadOnlyList<ImportRowError>> ValidateAsync(IReadOnlyList<OpeningStockImportRow> rows, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryOpeningStock);
        var errors = new List<ImportRowError>();
        var skus = rows.Select(r => MasterDataRules.NormalizeSku(r.Sku)).Where(s => s.Length > 0).Distinct().ToList();
        var codes = rows.Select(r => MasterDataRules.NormalizeCode(r.WarehouseCode)).Where(c => c.Length > 0).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => skus.Contains(p.Sku))
            .Select(p => new { p.ProductId, p.Sku, p.IsActive, p.UnitOfMeasure!.AllowsDecimal, Unit = p.UnitOfMeasure.Code })
            .ToDictionaryAsync(p => p.Sku, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var warehouses = await db.Warehouses.AsNoTracking().Where(w => codes.Contains(w.Code))
            .Select(w => new { w.WarehouseId, w.Code, w.Name, w.IsActive })
            .ToDictionaryAsync(w => w.Code, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var productIds = products.Values.Select(p => p.ProductId).ToList();
        var warehouseIds = warehouses.Values.Select(w => w.WarehouseId).ToList();
        var withTransactions = (await db.StockTransactions.AsNoTracking()
                .Where(t => productIds.Contains(t.ProductId) && warehouseIds.Contains(t.WarehouseId))
                .Select(t => new { t.ProductId, t.WarehouseId }).Distinct().ToListAsync(cancellationToken))
            .Select(x => (x.ProductId, x.WarehouseId)).ToHashSet();
        var seen = new Dictionary<(int, int), int>();

        foreach (var row in rows)
        {
            var sku = MasterDataRules.NormalizeSku(row.Sku);
            var code = MasterDataRules.NormalizeCode(row.WarehouseCode);
            void Error(string column, string message) => errors.Add(new ImportRowError(row.Row, column, message));

            var product = sku.Length == 0 ? null : products.GetValueOrDefault(sku);
            if (sku.Length == 0) Error("Sku", "Sku is required.");
            else if (product is null) Error("Sku", $"Product {sku} doesn't exist.");
            else if (!product.IsActive) Error("Sku", $"Product {sku} is inactive and can't be used.");

            var warehouse = code.Length == 0 ? null : warehouses.GetValueOrDefault(code);
            if (code.Length == 0) Error("WarehouseCode", "WarehouseCode is required.");
            else if (warehouse is null || !user.CanAccessWarehouse(warehouse.WarehouseId)) Error("WarehouseCode", $"Warehouse {code} doesn't exist.");
            else if (!warehouse.IsActive) Error("WarehouseCode", $"Warehouse {warehouse.Name} is inactive and can't be used.");

            if (!ImportValueParser.TryDecimal(row.Quantity, out var quantity) || quantity is null)
                Error("Quantity", string.IsNullOrWhiteSpace(row.Quantity) ? "Quantity is required." : "Quantity must be a number.");
            else
            {
                var v = new ValidationBuilder().Quantity(quantity.Value, "quantity", product?.AllowsDecimal ?? true);
                foreach (var e in ImportValueParser.Errors(v)) Error("Quantity", e.Detail);
            }

            if (!ImportValueParser.TryDecimal(row.UnitCost, out var unitCost) || unitCost is null)
                Error("UnitCost", string.IsNullOrWhiteSpace(row.UnitCost) ? "UnitCost is required for opening stock." : "UnitCost must be a number.");
            else
            {
                var v = new ValidationBuilder().Price(unitCost.Value, "unitCost", "Unit cost");
                foreach (var e in ImportValueParser.Errors(v)) Error("UnitCost", e.Detail);
            }

            if (product is not null && warehouse is not null)
            {
                var key = (product.ProductId, warehouse.WarehouseId);
                if (withTransactions.Contains(key))
                    Error("Sku", $"{product.Sku} already has transactions at {warehouse.Name}; opening stock is only for a product and warehouse without earlier transactions.");
                if (seen.TryGetValue(key, out var firstRow))
                    Error("Sku", $"{product.Sku} at {warehouse.Code} is already on row {firstRow}.");
                else
                    seen[key] = row.Row;
            }
        }
        return errors;
    }

    public async Task<int> CommitAsync(IReadOnlyList<OpeningStockImportRow> rows, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryOpeningStock);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0) throw AppException.Validation("file", "The file has no data rows.");

        return await db.ExecuteInTransactionAsync(async ct =>
        {
            // Validate again inside the transaction (rows may have changed since the dry run).
            var errors = await ValidateAsync(rows, ct);
            if (errors.Count > 0)
                throw new AppException(ErrorCodes.ValidationFailed,
                    $"The file has errors in {errors.Select(e => e.Row).Distinct().Count()} row(s); nothing was imported.",
                    errors.OrderBy(e => e.Row).Take(100).Select(e => new FieldError(ErrorCodes.ValidationFailed, e.Column, $"Row {e.Row}: {e.Message}")).ToList());

            var skus = rows.Select(r => MasterDataRules.NormalizeSku(r.Sku)).Distinct().ToList();
            var codes = rows.Select(r => MasterDataRules.NormalizeCode(r.WarehouseCode)).Distinct().ToList();
            var productIds = await db.Products.AsNoTracking().Where(p => skus.Contains(p.Sku))
                .ToDictionaryAsync(p => p.Sku, p => p.ProductId, StringComparer.OrdinalIgnoreCase, ct);
            var warehouseIds = await db.Warehouses.AsNoTracking().Where(w => codes.Contains(w.Code))
                .ToDictionaryAsync(w => w.Code, w => w.WarehouseId, StringComparer.OrdinalIgnoreCase, ct);

            var userId = user.RequireUserId();
            var posted = 0;
            foreach (var group in rows.GroupBy(r => warehouseIds[MasterDataRules.NormalizeCode(r.WarehouseCode)]).OrderBy(g => g.Key))
            {
                var adjustment = new StockAdjustment
                {
                    AdjustmentNumber = await numbers.NextAsync(DocumentType.ADJ, ct),
                    WarehouseId = group.Key,
                    Reason = AdjustmentReason.OpeningStock,
                    Notes = "Opening stock import",
                    Items = group.Select(r => new StockAdjustmentItem
                    {
                        ProductId = productIds[MasterDataRules.NormalizeSku(r.Sku)],
                        Mode = AdjustmentLineMode.Change,
                        QuantityChange = ParseDecimal(r.Quantity),
                        UnitCost = ParseDecimal(r.UnitCost),
                        OnHandAtSubmit = 0,
                    }).ToList(),
                };
                db.StockAdjustments.Add(adjustment);
                await db.SaveChangesAsync(ct);
                var key = adjustment.StockAdjustmentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                audit.Write(AuditActions.Create, AdjustmentEntityType, key,
                    $"{adjustment.AdjustmentNumber} created by opening stock import ({adjustment.Items.Count} line(s))",
                    new { adjustment.WarehouseId, adjustment.Reason, Lines = adjustment.Items.Count, Source = "import" });

                adjustment.Submit(userId, clock.UtcNow, requiresApproval: false); // BR-ADJ-06: posts without approval
                var result = await posting.PostAsync(new PostingRequest
                {
                    SourceType = PostingSourceType.StockAdjustment,
                    SourceId = adjustment.StockAdjustmentId,
                    IdempotencyKey = Guid.NewGuid(),
                    DocumentNumber = adjustment.AdjustmentNumber,
                    Lines = adjustment.Items.Select(i => new PostingLine
                    {
                        SourceLineId = i.StockAdjustmentItemId, ProductId = i.ProductId, WarehouseId = adjustment.WarehouseId,
                        TransactionType = TransactionType.OpeningStock, Quantity = i.QuantityChange!.Value, UnitCost = i.UnitCost,
                        UpdatesAverageCost = true,
                    }).ToList(),
                }, ct);
                foreach (var item in adjustment.Items)
                {
                    item.PostedQuantityChange = item.QuantityChange;
                    item.UnitCost = result.LineFor(item.StockAdjustmentItemId).UnitCost;
                }
                audit.Write(AuditActions.Post, AdjustmentEntityType, key, $"{adjustment.AdjustmentNumber} posted by opening stock import");
                await db.SaveChangesAsync(ct);
                posted += adjustment.Items.Count;
            }
            return posted;
        }, cancellationToken);
    }

    private static decimal ParseDecimal(string? value) =>
        ImportValueParser.TryDecimal(value, out var parsed) && parsed is { } v ? v : throw new InvalidOperationException($"'{value}' was validated as a number.");
}
