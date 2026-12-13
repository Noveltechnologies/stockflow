using StockFlow.Application.Common;

namespace StockFlow.Application.Purchasing.Contracts;

/// <summary>
/// Goods receipts against a purchase order (S-32, S-33; BR-PUR-06..08, 11, 12). Draft → Posted → Reversed. Posting and
/// reversing write stock through the posting service (Inventory/Posting) and take an Idempotency-Key. Real
/// implementation: <c>GoodsReceiptService</c>. Errors per method: docs/architecture/orders-contracts.md.
/// </summary>
public interface IGoodsReceiptService
{
    /// <summary>GET /goods-receipts — PurchaseOrders.View; scoped to the user's warehouses.</summary>
    Task<PagedResult<GoodsReceiptListItemDto>> ListAsync(GoodsReceiptFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /goods-receipts/{id} — PurchaseOrders.View.</summary>
    Task<GoodsReceiptDto> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Template for a new receipt of the PO (GET /purchase-orders/{id}/receipts/new): every open line with ordered,
    /// received, outstanding and max allowed; quantities 0. GoodsReceipts.Post; PO must be Approved or Partially Received.
    /// </summary>
    Task<GoodsReceiptDto> GetNewAsync(int purchaseOrderId, CancellationToken cancellationToken = default);

    /// <summary>POST /goods-receipts — GoodsReceipts.Post; creates a Draft (number allocated). At least one line above 0.</summary>
    Task<GoodsReceiptDto> CreateAsync(GoodsReceiptSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>PUT /goods-receipts/{id} — GoodsReceipts.Post; Draft only.</summary>
    Task<GoodsReceiptDto> UpdateAsync(int id, GoodsReceiptSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>DELETE /goods-receipts/{id} — GoodsReceipts.Post; Draft only.</summary>
    Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /goods-receipts/{id}/post (Idempotency-Key) — GoodsReceipts.Post. Stock in at net PO price, average cost
    /// updated, PO received quantities and status recalculated (BR-PUR-07/08). A replay with the same key returns the
    /// original result.
    /// </summary>
    Task<GoodsReceiptDto> PostAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /goods-receipts/{id}/reverse (Idempotency-Key) — Reversals.Post. Posted → Reversed while the PO is not
    /// Closed and stock allows (BR-PUR-11, BR-INV-04); offsetting ledger rows; PO quantities and status recalculated.
    /// </summary>
    Task<GoodsReceiptDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>GET /goods-receipts/{id}/pdf — PurchaseOrders.View; receipt note, file name "{GrnNumber}.pdf".</summary>
    Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default);
}
