using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.Application.Search;

/// <summary>
/// Global search (U2, S-06): up to 8 results grouped Documents (PO/SO/GRN/DSP/TRF/ADJ by number, warehouse scope
/// applied), Products (SKU, name, barcode) and Partners (suppliers, customers by code or name). Requires
/// Inventory.View or MasterData.View; each group also needs its own view permission. Replaces the Web host's
/// no-op fallback automatically (the fallback is registered with TryAdd after AddApplication).
/// </summary>
public sealed class SearchService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard) : ISearchService
{
    public const int MaxResults = 8;
    private const int PerSource = MaxResults;

    public async Task<IReadOnlyList<SearchResultDto>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        guard.RequireAny(Permissions.InventoryView, Permissions.MasterDataView);
        var term = query?.Trim() ?? "";
        if (term.Length < 2) return [];
        if (term.Length > 100) term = term[..100];

        var documents = await DocumentsAsync(term, cancellationToken);
        var products = new List<SearchResultDto>();
        var partners = new List<SearchResultDto>();
        if (user.HasPermission(Permissions.MasterDataView))
        {
            products = await db.Products.AsNoTracking()
                .Where(p => p.Sku.Contains(term) || p.Name.Contains(term) || p.Barcode == term)
                .OrderByDescending(p => p.Sku == term || p.Barcode == term).ThenByDescending(p => p.Sku.StartsWith(term)).ThenByDescending(p => p.IsActive).ThenBy(p => p.Sku)
                .Take(PerSource)
                .Select(p => new SearchResultDto(SearchResultKind.Product, p.Sku + " · " + p.Name, p.IsActive ? p.Barcode : "Inactive", "/products/" + p.ProductId))
                .ToListAsync(cancellationToken);
            var suppliers = await db.Suppliers.AsNoTracking()
                .Where(s => s.Code.Contains(term) || s.Name.Contains(term))
                .OrderByDescending(s => s.Code == term).ThenByDescending(s => s.IsActive).ThenBy(s => s.Name).Take(PerSource)
                .Select(s => new SearchResultDto(SearchResultKind.Partner, s.Name, "Supplier · " + s.Code, "/suppliers/" + s.SupplierId))
                .ToListAsync(cancellationToken);
            var customers = await db.Customers.AsNoTracking()
                .Where(c => c.Code.Contains(term) || c.Name.Contains(term))
                .OrderByDescending(c => c.Code == term).ThenByDescending(c => c.IsActive).ThenBy(c => c.Name).Take(PerSource)
                .Select(c => new SearchResultDto(SearchResultKind.Partner, c.Name, "Customer · " + c.Code, "/customers/" + c.CustomerId))
                .ToListAsync(cancellationToken);
            partners = Interleave(suppliers, customers).ToList();
        }
        return Combine(documents, products, partners);
    }

    /// <summary>Fills 8 slots fairly across the groups, keeping the group order Documents → Products → Partners.</summary>
    internal static IReadOnlyList<SearchResultDto> Combine(params List<SearchResultDto>[] groups)
    {
        var quota = new int[groups.Length];
        var remaining = MaxResults;
        while (remaining > 0)
        {
            var progressed = false;
            for (var g = 0; g < groups.Length && remaining > 0; g++)
            {
                if (quota[g] >= groups[g].Count) continue;
                quota[g]++;
                remaining--;
                progressed = true;
            }
            if (!progressed) break;
        }
        return groups.SelectMany((list, g) => list.Take(quota[g])).ToList();
    }

    private async Task<List<SearchResultDto>> DocumentsAsync(string term, CancellationToken ct)
    {
        var results = new List<SearchResultDto>();
        if (user.HasPermission(Permissions.PurchaseOrdersView))
        {
            results.AddRange(await db.PurchaseOrders.AsNoTracking().InScope(user, p => p.WarehouseId).Where(p => p.PoNumber.Contains(term))
                .OrderByDescending(p => p.PoNumber).Take(PerSource)
                .Select(p => new SearchResultDto(SearchResultKind.Document, p.PoNumber, "Purchase order · " + p.Supplier!.Name, "/purchase-orders/" + p.PurchaseOrderId))
                .ToListAsync(ct));
            results.AddRange(await db.GoodsReceipts.AsNoTracking().InScope(user, g => g.WarehouseId).Where(g => g.GrnNumber.Contains(term))
                .OrderByDescending(g => g.GrnNumber).Take(PerSource)
                .Select(g => new SearchResultDto(SearchResultKind.Document, g.GrnNumber, "Goods receipt · " + g.PurchaseOrder!.PoNumber, "/goods-receipts/" + g.GoodsReceiptId))
                .ToListAsync(ct));
        }
        if (user.HasPermission(Permissions.SalesOrdersView))
        {
            results.AddRange(await db.SalesOrders.AsNoTracking().InScope(user, s => s.WarehouseId).Where(s => s.SoNumber.Contains(term))
                .OrderByDescending(s => s.SoNumber).Take(PerSource)
                .Select(s => new SearchResultDto(SearchResultKind.Document, s.SoNumber, "Sales order · " + s.Customer!.Name, "/sales-orders/" + s.SalesOrderId))
                .ToListAsync(ct));
            results.AddRange(await db.SalesDispatches.AsNoTracking().InScope(user, d => d.WarehouseId).Where(d => d.DispatchNumber.Contains(term))
                .OrderByDescending(d => d.DispatchNumber).Take(PerSource)
                .Select(d => new SearchResultDto(SearchResultKind.Document, d.DispatchNumber, "Dispatch · " + d.SalesOrder!.SoNumber, "/dispatches/" + d.SalesDispatchId))
                .ToListAsync(ct));
        }
        if (user.HasPermission(Permissions.InventoryView))
        {
            results.AddRange(await db.StockTransfers.AsNoTracking().InScopeAny(user, t => t.SourceWarehouseId, t => t.DestinationWarehouseId)
                .Where(t => t.TransferNumber.Contains(term))
                .OrderByDescending(t => t.TransferNumber).Take(PerSource)
                .Select(t => new SearchResultDto(SearchResultKind.Document, t.TransferNumber, "Transfer · " + t.SourceWarehouse!.Name + " → " + t.DestinationWarehouse!.Name, "/transfers/" + t.StockTransferId))
                .ToListAsync(ct));
            results.AddRange(await db.StockAdjustments.AsNoTracking().InScope(user, a => a.WarehouseId).Where(a => a.AdjustmentNumber.Contains(term))
                .OrderByDescending(a => a.AdjustmentNumber).Take(PerSource)
                .Select(a => new SearchResultDto(SearchResultKind.Document, a.AdjustmentNumber, "Adjustment · " + a.Warehouse!.Name, "/adjustments/" + a.StockAdjustmentId))
                .ToListAsync(ct));
        }
        // Exact number first, then most recent numbers.
        return results.OrderByDescending(r => string.Equals(r.Title, term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<SearchResultDto> Interleave(List<SearchResultDto> a, List<SearchResultDto> b)
    {
        for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            if (i < a.Count) yield return a[i];
            if (i < b.Count) yield return b[i];
        }
    }
}
