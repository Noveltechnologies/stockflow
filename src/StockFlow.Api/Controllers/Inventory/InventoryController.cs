using StockFlow.Application.Common;
using StockFlow.Application.Inventory;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Inventory;

/// <summary>Stock on hand, low stock, in transit and ledger reconciliation (05-api.md "Inventory"). Read-only.</summary>
[Route(RoutePrefix + "inventory")]
public sealed class InventoryController(IInventoryQueryService inventory, IInventoryReconciliationService reconciliation) : ApiControllerBase
{
    /// <summary>Balances per product+warehouse (groupBy=Warehouse) or per product with warehouse rows (groupBy=Product).</summary>
    [HttpGet("balances")]
    [HasPermission(Permissions.InventoryView)]
    [ProducesResponseType<ApiResponse<PagedResult<StockBalanceListItemDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Balances([FromQuery] StockBalanceFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await inventory.ListBalancesAsync(filter, page, cancellationToken));

    /// <summary>Totals of on hand, reserved, available, incoming and value over all rows matching the filters.</summary>
    [HttpGet("balances/totals")]
    [HasPermission(Permissions.InventoryView)]
    [ProducesResponseType<ApiResponse<StockBalanceTotalsDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> BalanceTotals([FromQuery] StockBalanceFilter filter, CancellationToken cancellationToken) =>
        OkEnvelope(await inventory.GetBalanceTotalsAsync(filter, cancellationToken));

    [HttpGet("balances/{productId:int}/{warehouseId:int}")]
    [HasPermission(Permissions.InventoryView)]
    [ProducesResponseType<ApiResponse<StockBalanceDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Balance(int productId, int warehouseId, CancellationToken cancellationToken) =>
        OkEnvelope(await inventory.GetBalanceAsync(productId, warehouseId, cancellationToken));

    /// <summary>Product+warehouse pairs below minimum stock (BR-INV-10) with open PO quantity.</summary>
    [HttpGet("low-stock")]
    [HasPermission(Permissions.InventoryView)]
    [ProducesResponseType<ApiResponse<PagedResult<LowStockItemDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> LowStock([FromQuery] LowStockFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await inventory.ListLowStockAsync(filter, page, cancellationToken));

    /// <summary>Lines of transfers In Transit with days in transit (flagged after 7 days).</summary>
    [HttpGet("in-transit")]
    [HasPermission(Permissions.InventoryView)]
    [ProducesResponseType<ApiResponse<PagedResult<InTransitItemDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> InTransit([FromQuery] InTransitFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await inventory.ListInTransitAsync(filter, page, cancellationToken));

    /// <summary>R12: balance on hand vs ledger sum per product and warehouse; difference must be 0.</summary>
    [HttpGet("reconciliation")]
    [HasPermission(Permissions.InventoryOpeningStock)]
    [ProducesResponseType<ApiResponse<PagedResult<ReconciliationRowDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reconciliation([FromQuery] ReconciliationFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await reconciliation.ListAsync(filter, page, cancellationToken));

    [HttpGet("reconciliation/summary")]
    [HasPermission(Permissions.InventoryOpeningStock)]
    [ProducesResponseType<ApiResponse<ReconciliationSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReconciliationSummary([FromQuery] ReconciliationFilter filter, CancellationToken cancellationToken) =>
        OkEnvelope(await reconciliation.GetSummaryAsync(filter, cancellationToken));
}
