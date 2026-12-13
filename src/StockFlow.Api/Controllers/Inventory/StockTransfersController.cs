using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Application.Transfers.Contracts;

namespace StockFlow.Api.Controllers.Inventory;

/// <summary>Stock transfers (05-api "/stock-transfers", BR-TRF-01..08). † = Idempotency-Key required (dispatch, receive).</summary>
[Route(RoutePrefix + "stock-transfers")]
public sealed class StockTransfersController(IStockTransferService transfers) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.InventoryView)]
    public async Task<IActionResult> List([FromQuery] TransferFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await transfers.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.InventoryView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await transfers.GetAsync(id, cancellationToken));

    /// <summary>Every active warehouse (destination choices, BR-TRF-01).</summary>
    [HttpGet("destinations")]
    [HasPermission(Permissions.TransfersCreate)]
    public async Task<IActionResult> Destinations(CancellationToken cancellationToken) =>
        OkEnvelope(await transfers.GetDestinationWarehousesAsync(cancellationToken));

    /// <summary>Product picker with on hand and available at the source (in scope).</summary>
    [HttpGet("products")]
    [HasPermission(Permissions.TransfersCreate)]
    public async Task<IActionResult> Products([FromQuery] int sourceWarehouseId, [FromQuery] string? search, [FromQuery] int take = 20, CancellationToken cancellationToken = default) =>
        OkEnvelope(await transfers.SearchProductsAsync(sourceWarehouseId, search, take, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.TransfersCreate)]
    public async Task<IActionResult> Create(TransferSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}stock-transfers/{dto.StockTransferId}", dto, $"Transfer {dto.TransferNumber} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.TransfersCreate)]
    public async Task<IActionResult> Update(int id, TransferSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Transfer {dto.TransferNumber} saved");
    }

    /// <summary>Deletes a draft that was never submitted (creator only). rowVersion in the body or as ?rowVersion= (base64).</summary>
    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.TransfersCreate)]
    public async Task<IActionResult> Delete(int id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] StockDocActionRequest? request,
        [FromQuery] string? rowVersion, CancellationToken cancellationToken)
    {
        await transfers.DeleteAsync(id, StockAdjustmentsController.RowVersionOf(request, rowVersion), cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:int}/submit")]
    [HasPermission(Permissions.TransfersCreate)]
    public async Task<IActionResult> Submit(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.SubmitAsync(id, request.RowVersion ?? [], cancellationToken);
        return OkEnvelope(dto, $"Transfer {dto.TransferNumber} submitted for approval");
    }

    [HttpPost("{id:int}/approve")]
    [HasPermission(Permissions.TransfersApprove)]
    public async Task<IActionResult> Approve(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.ApproveAsync(id, request.RowVersion ?? [], cancellationToken);
        return OkEnvelope(dto, $"Transfer {dto.TransferNumber} approved");
    }

    [HttpPost("{id:int}/reject")]
    [HasPermission(Permissions.TransfersApprove)]
    public async Task<IActionResult> Reject(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.RejectAsync(id, request.Reason ?? "", request.RowVersion ?? [], cancellationToken);
        return OkEnvelope(dto, $"Transfer {dto.TransferNumber} rejected");
    }

    [HttpPost("{id:int}/dispatch")]
    [HasPermission(Permissions.TransfersDispatch)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Dispatch(int id, TransferDispatchRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.DispatchAsync(id, request, IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, $"Transfer {dto.TransferNumber} dispatched");
    }

    [HttpPost("{id:int}/receive")]
    [HasPermission(Permissions.TransfersReceive)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Receive(int id, TransferReceiveRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.ReceiveAsync(id, request, IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, dto.Status == Domain.Enums.TransferStatus.VarianceReview
            ? $"Transfer {dto.TransferNumber} received with a variance" : $"Transfer {dto.TransferNumber} received");
    }

    [HttpPost("{id:int}/acknowledge-variance")]
    [HasPermission(Permissions.TransfersApprove)]
    public async Task<IActionResult> AcknowledgeVariance(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.AcknowledgeVarianceAsync(id, request.Comment ?? request.Reason, request.RowVersion ?? [], cancellationToken);
        return OkEnvelope(dto, $"Transfer {dto.TransferNumber} variance acknowledged");
    }

    [HttpPost("{id:int}/cancel")]
    [HasPermission(Permissions.TransfersCreate)]
    public async Task<IActionResult> Cancel(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await transfers.CancelAsync(id, request.Reason ?? "", request.RowVersion ?? [], cancellationToken);
        return OkEnvelope(dto, $"Transfer {dto.TransferNumber} cancelled");
    }

    /// <summary>The transfer note (application/pdf); Approved and later, not Cancelled.</summary>
    [HttpGet("{id:int}/pdf")]
    [HasPermission(Permissions.InventoryView)]
    [Produces("application/pdf", "application/json")]
    public async Task<IActionResult> Pdf(int id, CancellationToken cancellationToken)
    {
        var file = await transfers.GetTransferNotePdfAsync(id, cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
