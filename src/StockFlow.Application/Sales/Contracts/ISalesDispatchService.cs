using StockFlow.Application.Common;

namespace StockFlow.Application.Sales.Contracts;

/// <summary>
/// Dispatches against a confirmed sales order (S-37, S-38; BR-SAL-05, 06, 09, 10). Draft → Posted → Reversed. Posting
/// and reversing go through the posting service and take an Idempotency-Key. Real implementation:
/// <c>SalesDispatchService</c>. Errors per method: docs/architecture/orders-contracts.md.
/// </summary>
public interface ISalesDispatchService
{
    /// <summary>GET /sales-dispatches — SalesOrders.View; scoped.</summary>
    Task<PagedResult<SalesDispatchListItemDto>> ListAsync(SalesDispatchFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /sales-dispatches/{id} — SalesOrders.View.</summary>
    Task<SalesDispatchDto> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Template for a new dispatch of the SO (GET /sales-orders/{id}/dispatches/new): every line with an open
    /// reservation, quantities 0. SalesDispatches.Post; SO must be Confirmed or Partially Dispatched.
    /// </summary>
    Task<SalesDispatchDto> GetNewAsync(int salesOrderId, CancellationToken cancellationToken = default);

    /// <summary>POST /sales-dispatches — SalesDispatches.Post; creates a Draft. At least one line above 0, each ≤ reserved remaining.</summary>
    Task<SalesDispatchDto> CreateAsync(SalesDispatchSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>PUT /sales-dispatches/{id} — SalesDispatches.Post; Draft only.</summary>
    Task<SalesDispatchDto> UpdateAsync(int id, SalesDispatchSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>DELETE /sales-dispatches/{id} — SalesDispatches.Post; Draft only.</summary>
    Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /sales-dispatches/{id}/post (Idempotency-Key) — on hand and reserved reduced; unit cost = average; SO status recalculated.</summary>
    Task<SalesDispatchDto> PostAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>POST /sales-dispatches/{id}/reverse (Idempotency-Key) — Reversals.Post; SO not Closed; stock and reservation restored.</summary>
    Task<SalesDispatchDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>GET /sales-dispatches/{id}/pdf — SalesOrders.View; delivery note, file name "{DispatchNumber}.pdf".</summary>
    Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default);
}
