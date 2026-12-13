using StockFlow.Application.Common;

namespace StockFlow.Application.Adjustments.Contracts;

/// <summary>
/// Stock adjustments (S-23..S-25; BR-ADJ-01..07, 02-workflows "Stock adjustment", 05-api "/stock-adjustments").
/// Pages and the API call this interface; DTOs are the API DTOs (UI-R1). Every method checks permission
/// (403 <c>forbidden</c>) and warehouse scope (404 <c>not_found</c>) itself. Error codes per method are listed in
/// docs/architecture/stockdocs-contracts.md. Until the real implementation lands, StockFlow.Web/Mocks/StockDocs
/// provides an in-memory one (setting <c>StockFlow:UseMockServices</c>).
/// </summary>
public interface IStockAdjustmentService
{
    /// <summary>GET /stock-adjustments. Inventory.View; rows limited to warehouses in scope. Sort fields: number, createdAt, warehouse, reason, status, valueOfChange (default -createdAt).</summary>
    Task<PagedResult<AdjustmentListItemDto>> ListAsync(AdjustmentFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /stock-adjustments/{id}. Inventory.View + warehouse in scope; lines carry current on hand and the on-hand-moved flag.</summary>
    Task<AdjustmentDto> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>Form data: reason codes the user may pick (Opening Stock only with Inventory.OpeningStock), threshold, currency. Adjustments.Create.</summary>
    Task<AdjustmentFormOptionsDto> GetFormOptionsAsync(CancellationToken cancellationToken = default);

    /// <summary>Product search for the form lines: active products with on hand and average cost at <paramref name="warehouseId"/>. Adjustments.Create + scope.</summary>
    Task<IReadOnlyList<AdjustmentProductOptionDto>> SearchProductsAsync(int warehouseId, string? term, int take = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// Server preview of an unsaved form (UI-R2): resulting change and value per line, totals and whether approval
    /// will be needed (BR-ADJ-03) with the sentence to show. Never fails on incomplete lines; they are skipped.
    /// Adjustments.Create + scope. No side effects.
    /// </summary>
    Task<AdjustmentPreviewDto> PreviewAsync(AdjustmentSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>POST /stock-adjustments → Draft with a new ADJ number. Adjustments.Create (Opening Stock: Inventory.OpeningStock).</summary>
    Task<AdjustmentDto> CreateAsync(AdjustmentSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>PUT /stock-adjustments/{id}: replaces header and lines of a Draft. <see cref="AdjustmentSaveRequest.RowVersion"/> required.</summary>
    Task<AdjustmentDto> UpdateAsync(int id, AdjustmentSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>DELETE /stock-adjustments/{id}: a Draft never submitted, by its creator (BR-GEN-03).</summary>
    Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/submit †. Draft → Posted (no approval needed, posting runs) or Submitted (BR-ADJ-03). Captures OnHandAtSubmit per line.</summary>
    Task<AdjustmentDto> SubmitAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/approve †. Submitted → Posted; posting runs (BR-ADJ-07 re-checks stock). Adjustments.Approve, not creator/submitter.</summary>
    Task<AdjustmentDto> ApproveAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/reject. Submitted → Draft with reason. Adjustments.Approve, not creator/submitter.</summary>
    Task<AdjustmentDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/cancel. Draft or Submitted → Cancelled. Adjustments.Create. The reason is optional (no column; written to the audit entry).</summary>
    Task<AdjustmentDto> CancelAsync(int id, string? reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/reverse †. Posted → Reversed with offsetting ledger rows (BR-INV-06, BR-INV-04). Reversals.Post; reason required.</summary>
    Task<AdjustmentDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default);
}
