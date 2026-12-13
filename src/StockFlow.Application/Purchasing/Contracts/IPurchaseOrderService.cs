using StockFlow.Application.Common;

namespace StockFlow.Application.Purchasing.Contracts;

/// <summary>Extra allowedActions names used by order documents that are not workflow transitions.</summary>
public static class OrderDocumentActions
{
    /// <summary>Download the document PDF (PO, goods receipt note, delivery note).</summary>
    public const string Print = "print";
}

/// <summary>
/// Purchase orders (S-29..S-31; 02-workflows "Purchase order"; BR-PUR-01..10). Pages and /api/v1/purchase-orders call
/// this interface; the real implementation is <c>PurchaseOrderService</c> in this folder's parent (picked up by the
/// convention scan). Every method checks permission (403 forbidden) and warehouse scope (404 not_found), writes an
/// audit row for changes, and returns the document re-read after the change. Errors per method:
/// docs/architecture/orders-contracts.md.
/// </summary>
public interface IPurchaseOrderService
{
    /// <summary>GET /purchase-orders — PurchaseOrders.View; rows limited to the user's warehouses.</summary>
    Task<PagedResult<PurchaseOrderListItemDto>> ListAsync(PurchaseOrderFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /purchase-orders/{id} — PurchaseOrders.View.</summary>
    Task<PurchaseOrderDto> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>POST /purchase-orders — PurchaseOrders.Create. New Draft; number allocated on this first save.</summary>
    Task<PurchaseOrderDto> CreateAsync(PurchaseOrderSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>PUT /purchase-orders/{id} — PurchaseOrders.Create; Draft only; replaces header and lines.</summary>
    Task<PurchaseOrderDto> UpdateAsync(int id, PurchaseOrderSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>DELETE /purchase-orders/{id} — PurchaseOrders.Create; Draft never submitted, by its creator (BR-GEN-03).</summary>
    Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /purchase-orders/{id}/submit — Draft → Approved (auto, total ≤ threshold) or Submitted (BR-PUR-04).</summary>
    Task<PurchaseOrderDto> SubmitAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /purchase-orders/{id}/approve — PurchaseOrders.Approve; Submitted → Approved; not creator or submitter.</summary>
    Task<PurchaseOrderDto> ApproveAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /purchase-orders/{id}/reject — PurchaseOrders.Approve; Submitted → Draft with a reason.</summary>
    Task<PurchaseOrderDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /purchase-orders/{id}/cancel — PurchaseOrders.Create; Draft/Submitted/Approved with no receipts, reason.</summary>
    Task<PurchaseOrderDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /purchase-orders/{id}/close — PurchaseOrders.Approve; short-close Partially Received → Closed, reason.</summary>
    Task<PurchaseOrderDto> CloseAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>GET /purchase-orders/{id}/pdf — PurchaseOrders.View; application/pdf bytes, file name "{PoNumber}.pdf".</summary>
    Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default);
}
