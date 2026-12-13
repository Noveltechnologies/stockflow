using StockFlow.Application.Common;
using StockFlow.Application.Inventory;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Inventory;

/// <summary>The stock ledger (R04, S-20). Read-only: rows are written only by the posting engine.</summary>
[Route(RoutePrefix + "stock-transactions")]
public sealed class StockTransactionsController(IInventoryQueryService inventory) : ApiControllerBase
{
    /// <summary>Ledger rows; date range defaults to this month in the business time zone.</summary>
    [HttpGet]
    [HasPermission(Permissions.InventoryView)]
    [ProducesResponseType<ApiResponse<PagedResult<StockTransactionListItemDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] StockTransactionFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await inventory.ListTransactionsAsync(filter, page, cancellationToken));

    [HttpGet("{id:long}")]
    [HasPermission(Permissions.InventoryView)]
    [ProducesResponseType<ApiResponse<StockTransactionDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(long id, CancellationToken cancellationToken) =>
        OkEnvelope(await inventory.GetTransactionAsync(id, cancellationToken));
}
