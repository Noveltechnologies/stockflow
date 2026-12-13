using StockFlow.Application.Common;
using StockFlow.Application.Lookups;

namespace StockFlow.Application.Transfers.Contracts;

/// <summary>
/// Stock transfers between warehouses (S-26..S-28; BR-TRF-01..08, 02-workflows "Stock transfer", 05-api
/// "/stock-transfers"). Pages and the API call this interface; DTOs are the API DTOs (UI-R1). A transfer is visible
/// when its source or its destination is in the user's scope (Inventory.View). Error codes per method are listed in
/// docs/architecture/stockdocs-contracts.md. Mock implementation: StockFlow.Web/Mocks/StockDocs.
/// </summary>
public interface IStockTransferService
{
    /// <summary>GET /stock-transfers. Inventory.View; source or destination in scope. Sort fields: number, createdAt, source, destination, status (default -createdAt).</summary>
    Task<PagedResult<TransferListItemDto>> ListAsync(TransferFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /stock-transfers/{id}. Inventory.View + source or destination in scope.</summary>
    Task<TransferDto> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>Destination choices for the form: every active warehouse (not limited to scope, BR-TRF-01). Transfers.Create.</summary>
    Task<IReadOnlyList<WarehouseRefDto>> GetDestinationWarehousesAsync(CancellationToken cancellationToken = default);

    /// <summary>Product search for form lines with available quantity at the source. Transfers.Create + source in scope.</summary>
    Task<IReadOnlyList<TransferProductOptionDto>> SearchProductsAsync(int sourceWarehouseId, string? term, int take = 20, CancellationToken cancellationToken = default);

    /// <summary>POST /stock-transfers → Draft with a new TRF number. Transfers.Create; source in scope; destination active and ≠ source.</summary>
    Task<TransferDto> CreateAsync(TransferSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>PUT /stock-transfers/{id}: replaces header and lines of a Draft. RowVersion required.</summary>
    Task<TransferDto> UpdateAsync(int id, TransferSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>DELETE /stock-transfers/{id}: a Draft never submitted, by its creator.</summary>
    Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/submit. Draft → Submitted. Transfers.Create, source in scope.</summary>
    Task<TransferDto> SubmitAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/approve. Submitted → Approved; no reservation. Transfers.Approve, not the requester (BR-TRF-03).</summary>
    Task<TransferDto> ApproveAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/reject. Submitted → Draft with reason. Transfers.Approve, not the requester.</summary>
    Task<TransferDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /{id}/dispatch †. Approved → In Transit; Transfer Out posted at current average cost (BR-TRF-04).
    /// Each line 0 ≤ dispatched ≤ requested and ≤ available at source; at least one line &gt; 0; remainder dropped.
    /// Transfers.Dispatch + source in scope.
    /// </summary>
    Task<TransferDto> DispatchAsync(int id, TransferDispatchRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /{id}/receive †. In Transit → Received, or Variance Review when any line is short (BR-TRF-05/06).
    /// Each line 0 ≤ received ≤ dispatched; a short line needs a variance reason. Transfers.Receive + destination in scope.
    /// </summary>
    Task<TransferDto> ReceiveAsync(int id, TransferReceiveRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/acknowledge-variance. Variance Review → Received; no stock change. Transfers.Approve, not the receiver (BR-TRF-07). Comment goes to the audit entry.</summary>
    Task<TransferDto> AcknowledgeVarianceAsync(int id, string? comment, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /{id}/cancel. Draft, Submitted or Approved → Cancelled (BR-TRF-08); reason required. Transfers.Create, source in scope.</summary>
    Task<TransferDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>GET /{id}/pdf: the transfer note (application/pdf). Inventory.View + in scope; only when allowedActions contains "print".</summary>
    Task<TransferNoteFile> GetTransferNotePdfAsync(int id, CancellationToken cancellationToken = default);
}
