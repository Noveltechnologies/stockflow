using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.MasterData;
using StockFlow.Application.Security;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Imports;

/// <summary>
/// Dry-run validation of opening-stock rows (BR-ADJ-06, BR-GEN-07). The commit needs the posting engine and is
/// implemented by the adjustments module: replace <see cref="CommitAsync"/> (and set <see cref="CommitAvailable"/>)
/// there — keep this class name so the convention registration stays unique.
/// </summary>
public sealed class OpeningStockImportService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard) : IOpeningStockImporter
{
    public bool CommitAvailable => false;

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

    public Task<int> CommitAsync(IReadOnlyList<OpeningStockImportRow> rows, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryOpeningStock);
        throw new AppException(ErrorCodes.InvalidTransition,
            "Opening stock import is not available yet: it needs the stock posting engine. The check (dry run) works; commit will follow with the adjustments module.");
    }
}
