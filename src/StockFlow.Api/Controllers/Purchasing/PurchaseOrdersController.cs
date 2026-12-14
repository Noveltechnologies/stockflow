using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Purchasing;

/// <summary>Purchase orders (05-api "Purchase orders"; S-29..S-31): CRUD for drafts, action sub-resources, PDF.</summary>
[Route(RoutePrefix + "purchase-orders")]
public sealed class PurchaseOrdersController(IPurchaseOrderService orders, IGoodsReceiptService receipts) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.PurchaseOrdersView)]
    public async Task<IActionResult> List([FromQuery] PurchaseOrderFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await orders.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.PurchaseOrdersView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await orders.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.PurchaseOrdersCreate)]
    public async Task<IActionResult> Create(PurchaseOrderSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}purchase-orders/{dto.PurchaseOrderId}", dto, $"{dto.PoNumber} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.PurchaseOrdersCreate)]
    public async Task<IActionResult> Update(int id, PurchaseOrderSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"{dto.PoNumber} saved");
    }

    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.PurchaseOrdersCreate)]
    public async Task<IActionResult> Delete(int id, [FromQuery] string? rowVersion,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DocumentActionRequest? body, CancellationToken cancellationToken)
    {
        await orders.DeleteAsync(id, OrderApi.DeleteRowVersion(body, rowVersion), cancellationToken);
        return OkEnvelope<object?>(null, "Purchase order deleted");
    }

    [HttpPost("{id:int}/submit")]
    [HasPermission(Permissions.PurchaseOrdersCreate)]
    public async Task<IActionResult> Submit(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.SubmitAsync(id, OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, dto.IsAutoApproved ? $"{dto.PoNumber} submitted and approved automatically" : $"{dto.PoNumber} submitted for approval");
    }

    [HttpPost("{id:int}/approve")]
    [HasPermission(Permissions.PurchaseOrdersApprove)]
    public async Task<IActionResult> Approve(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.ApproveAsync(id, OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, $"{dto.PoNumber} approved");
    }

    [HttpPost("{id:int}/reject")]
    [HasPermission(Permissions.PurchaseOrdersApprove)]
    public async Task<IActionResult> Reject(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.RejectAsync(id, request.Reason ?? "", OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, $"{dto.PoNumber} rejected");
    }

    [HttpPost("{id:int}/cancel")]
    [HasPermission(Permissions.PurchaseOrdersCreate)]
    public async Task<IActionResult> Cancel(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.CancelAsync(id, request.Reason ?? "", OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, $"{dto.PoNumber} cancelled");
    }

    [HttpPost("{id:int}/close")]
    [HasPermission(Permissions.PurchaseOrdersApprove)]
    public async Task<IActionResult> Close(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await orders.CloseAsync(id, request.Reason ?? "", OrderApi.RowVersion(request), cancellationToken);
        return OkEnvelope(dto, $"{dto.PoNumber} short-closed");
    }

    /// <summary>Template for a new goods receipt of this PO (open lines, quantities 0).</summary>
    [HttpGet("{id:int}/receipts/new")]
    [HasPermission(Permissions.GoodsReceiptsPost)]
    public async Task<IActionResult> NewReceipt(int id, CancellationToken cancellationToken) => OkEnvelope(await receipts.GetNewAsync(id, cancellationToken));

    [HttpGet("{id:int}/pdf")]
    [HasPermission(Permissions.PurchaseOrdersView)]
    [Produces(OrderApi.PdfContentType, "application/json")]
    public async Task<IActionResult> Pdf(int id, CancellationToken cancellationToken)
    {
        var dto = await orders.GetAsync(id, cancellationToken);
        return File(await orders.GetPdfAsync(id, cancellationToken), OrderApi.PdfContentType, $"{dto.PoNumber}.pdf");
    }
}
