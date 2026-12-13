using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Inventory;

/// <summary>Body of an action that only needs the row version (and, for some, a reason or comment).</summary>
public sealed record StockDocActionRequest(byte[]? RowVersion, string? Reason = null, string? Comment = null);

/// <summary>Stock adjustments (05-api "/stock-adjustments", BR-ADJ-01..07). † = Idempotency-Key required.</summary>
[Route(RoutePrefix + "stock-adjustments")]
public sealed class StockAdjustmentsController(IStockAdjustmentService adjustments) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.InventoryView)]
    public async Task<IActionResult> List([FromQuery] AdjustmentFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await adjustments.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.InventoryView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await adjustments.GetAsync(id, cancellationToken));

    /// <summary>Reasons the user may choose, approval threshold, currency.</summary>
    [HttpGet("form-options")]
    [HasPermission(Permissions.AdjustmentsCreate)]
    public async Task<IActionResult> FormOptions(CancellationToken cancellationToken) => OkEnvelope(await adjustments.GetFormOptionsAsync(cancellationToken));

    /// <summary>Product picker for a warehouse in scope: on hand, available, average cost, has transactions.</summary>
    [HttpGet("products")]
    [HasPermission(Permissions.AdjustmentsCreate)]
    public async Task<IActionResult> Products([FromQuery] int warehouseId, [FromQuery] string? search, [FromQuery] int take = 20, CancellationToken cancellationToken = default) =>
        OkEnvelope(await adjustments.SearchProductsAsync(warehouseId, search, take, cancellationToken));

    /// <summary>Server preview of an unsaved form: resulting change, values and approval hint (no side effects).</summary>
    [HttpPost("preview")]
    [HasPermission(Permissions.AdjustmentsCreate)]
    public async Task<IActionResult> Preview(AdjustmentSaveRequest request, CancellationToken cancellationToken) =>
        OkEnvelope(await adjustments.PreviewAsync(request, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.AdjustmentsCreate)]
    public async Task<IActionResult> Create(AdjustmentSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await adjustments.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}stock-adjustments/{dto.StockAdjustmentId}", dto, $"Adjustment {dto.AdjustmentNumber} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.AdjustmentsCreate)]
    public async Task<IActionResult> Update(int id, AdjustmentSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await adjustments.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Adjustment {dto.AdjustmentNumber} saved");
    }

    /// <summary>Deletes a draft that was never submitted (creator only). rowVersion in the body or as ?rowVersion= (base64).</summary>
    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.AdjustmentsCreate)]
    public async Task<IActionResult> Delete(int id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] StockDocActionRequest? request,
        [FromQuery] string? rowVersion, CancellationToken cancellationToken)
    {
        await adjustments.DeleteAsync(id, RowVersionOf(request, rowVersion), cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:int}/submit")]
    [HasPermission(Permissions.AdjustmentsCreate)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Submit(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await adjustments.SubmitAsync(id, request.RowVersion ?? [], IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, dto.Status == Domain.Enums.AdjustmentStatus.Posted ? $"Adjustment {dto.AdjustmentNumber} posted" : $"Adjustment {dto.AdjustmentNumber} submitted for approval");
    }

    [HttpPost("{id:int}/approve")]
    [HasPermission(Permissions.AdjustmentsApprove)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Approve(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await adjustments.ApproveAsync(id, request.RowVersion ?? [], IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, $"Adjustment {dto.AdjustmentNumber} approved and posted");
    }

    [HttpPost("{id:int}/reject")]
    [HasPermission(Permissions.AdjustmentsApprove)]
    public async Task<IActionResult> Reject(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await adjustments.RejectAsync(id, request.Reason ?? "", request.RowVersion ?? [], cancellationToken);
        return OkEnvelope(dto, $"Adjustment {dto.AdjustmentNumber} rejected");
    }

    [HttpPost("{id:int}/cancel")]
    [HasPermission(Permissions.AdjustmentsCreate)]
    public async Task<IActionResult> Cancel(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await adjustments.CancelAsync(id, request.Reason, request.RowVersion ?? [], cancellationToken);
        return OkEnvelope(dto, $"Adjustment {dto.AdjustmentNumber} cancelled");
    }

    [HttpPost("{id:int}/reverse")]
    [HasPermission(Permissions.ReversalsPost)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Reverse(int id, StockDocActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await adjustments.ReverseAsync(id, request.Reason ?? "", request.RowVersion ?? [], IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, $"Adjustment {dto.AdjustmentNumber} reversed");
    }

    internal static byte[] RowVersionOf(StockDocActionRequest? body, string? query)
    {
        if (body?.RowVersion is { Length: > 0 } fromBody) return fromBody;
        if (string.IsNullOrWhiteSpace(query)) return [];
        try { return Convert.FromBase64String(query); }
        catch (FormatException) { throw AppException.Validation("rowVersion", "rowVersion must be base64."); }
    }
}
