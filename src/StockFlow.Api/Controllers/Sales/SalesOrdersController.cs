using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using StockFlow.Api.Controllers.Purchasing;
using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Sales;

/// <summary>Sales orders (05-api "Sales orders"; S-34..S-36): CRUD for drafts, confirm / cancel / close.</summary>
[Route(RoutePrefix + "sales-orders")]
public sealed class SalesOrdersController(ISalesOrderService orders, ISalesDispatchService dispatches) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.SalesOrdersView)]
    public async Task<IActionResult> List([FromQuery] SalesOrderFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await orders.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.SalesOrdersView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await orders.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.SalesOrdersCreate)]
    public async Task<IActionResult> Create(SalesOrderSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}sales-orders/{dto.SalesOrderId}", dto, $"{dto.SoNumber} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.SalesOrdersCreate)]
    public async Task<IActionResult> Update(int id, SalesOrderSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"{dto.SoNumber} saved");
    }

    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.SalesOrdersCreate)]
    public async Task<IActionResult> Delete(int id, [FromQuery] string? rowVersion,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DocumentActionRequest? body, CancellationToken cancellationToken)
    {
        await orders.DeleteAsync(id, OrderApi.DeleteRowVersion(body, rowVersion), cancellationToken);
        return OkEnvelope<object?>(null, "Sales order deleted");
    }

    [HttpPost("{id:int}/confirm")]
    [HasPermission(Permissions.SalesOrdersConfirm)]
    public async Task<IActionResult> Confirm(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.ConfirmAsync(id, OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, $"{dto.SoNumber} confirmed; stock reserved");
    }

    [HttpPost("{id:int}/cancel")]
    [HasPermission(Permissions.SalesOrdersConfirm)]
    public async Task<IActionResult> Cancel(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.CancelAsync(id, request.Reason ?? "", OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, $"{dto.SoNumber} cancelled");
    }

    [HttpPost("{id:int}/close")]
    [HasPermission(Permissions.SalesOrdersConfirm)]
    public async Task<IActionResult> Close(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.CloseAsync(id, request.Reason ?? "", OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, $"{dto.SoNumber} short-closed");
    }

    /// <summary>Template for a new dispatch of this SO (lines with an open reservation, quantities 0).</summary>
    [HttpGet("{id:int}/dispatches/new")]
    [HasPermission(Permissions.SalesDispatchesPost)]
    public async Task<IActionResult> NewDispatch(int id, CancellationToken cancellationToken) => OkEnvelope(await dispatches.GetNewAsync(id, cancellationToken));
}
