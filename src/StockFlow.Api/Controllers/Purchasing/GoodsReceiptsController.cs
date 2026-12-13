using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using StockFlow.Api.Filters;
using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Purchasing;

/// <summary>Goods receipts (05-api "Goods receipts"; S-32, S-33). Post and reverse need an Idempotency-Key header.</summary>
[Route(RoutePrefix + "goods-receipts")]
public sealed class GoodsReceiptsController(IGoodsReceiptService receipts) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.PurchaseOrdersView)]
    public async Task<IActionResult> List([FromQuery] GoodsReceiptFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await receipts.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.PurchaseOrdersView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await receipts.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.GoodsReceiptsPost)]
    public async Task<IActionResult> Create(GoodsReceiptSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await receipts.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}goods-receipts/{dto.GoodsReceiptId}", dto, $"{dto.GrnNumber} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.GoodsReceiptsPost)]
    public async Task<IActionResult> Update(int id, GoodsReceiptSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await receipts.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"{dto.GrnNumber} saved");
    }

    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.GoodsReceiptsPost)]
    public async Task<IActionResult> Delete(int id, [FromQuery] string? rowVersion,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DocumentActionRequest? body, CancellationToken cancellationToken)
    {
        await receipts.DeleteAsync(id, OrderApi.DeleteRowVersion(body, rowVersion), cancellationToken);
        return OkEnvelope<object?>(null, "Goods receipt deleted");
    }

    [HttpPost("{id:int}/post")]
    [HasPermission(Permissions.GoodsReceiptsPost)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Post(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await receipts.PostAsync(id, OrderApi.RowVersion(request), IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, $"{dto.GrnNumber} posted");
    }

    [HttpPost("{id:int}/reverse")]
    [HasPermission(Permissions.ReversalsPost)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Reverse(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await receipts.ReverseAsync(id, request.Reason ?? "", OrderApi.RowVersion(request), IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, $"{dto.GrnNumber} reversed");
    }

    [HttpGet("{id:int}/pdf")]
    [HasPermission(Permissions.PurchaseOrdersView)]
    [Produces(OrderApi.PdfContentType, "application/json")]
    public async Task<IActionResult> Pdf(int id, CancellationToken cancellationToken)
    {
        var dto = await receipts.GetAsync(id, cancellationToken);
        return File(await receipts.GetPdfAsync(id, cancellationToken), OrderApi.PdfContentType, $"{dto.GrnNumber}.pdf");
    }
}
