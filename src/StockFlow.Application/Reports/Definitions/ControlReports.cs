using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Inventory;
using StockFlow.Application.Security;

namespace StockFlow.Application.Reports.Definitions;

/// <summary>
/// R12 Ledger reconciliation (BR-INV-08): every balance's on hand against the sum of its ledger rows, using the posting
/// module's reconciliation query (the same one the nightly job and GET /inventory/reconciliation use). Restricted to
/// Inventory.OpeningStock on top of Reports.View.
/// </summary>
public sealed class LedgerReconciliationReport : ReportBase
{
    public override string Code => "R12";
    public override string Name => "Ledger reconciliation";
    public override string Description => "Does every balance equal the sum of its ledger rows?";
    public override ReportGroup Group => ReportGroup.Control;
    public override string Permission => Permissions.InventoryOpeningStock;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("sku", "SKU"), new("product", "Product"), new("warehouse", "Warehouse"),
        new("balanceOnHand", "Balance on hand", ReportColumnType.Quantity), new("ledgerSum", "Ledger sum", ReportColumnType.Quantity),
        new("difference", "Difference", ReportColumnType.Quantity),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters =>
        [new("differencesOnly", "Differences only", ReportFilterKind.Bool, DefaultValue: "false")];

    public override IReadOnlyList<string> TotalColumns => ["difference"];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var balances = ctx.InWarehouse(ctx.Db.InventoryBalances.AsNoTracking(), filter, b => b.WarehouseId);
        var rows = ReconciliationQueries.Rows(ctx.Db, balances);
        if (filter.GetBool("differencesOnly") == true) rows = rows.Where(r => r.Difference != 0);
        var list = await rows.OrderByDescending(r => r.Difference != 0).ThenBy(r => r.Sku).ThenBy(r => r.WarehouseName)
            .Take(maxRows).ToListAsync(ct);
        return list.Select(r => new ReportRow([r.Sku, r.ProductName, r.WarehouseName, r.BalanceOnHand, r.LedgerSum, r.Difference])).ToList();
    }
}
