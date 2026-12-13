namespace StockFlow.Application.Purchasing.Contracts;

/// <summary>
/// Body of a document action sub-resource (POST /purchase-orders/{id}/approve, /sales-dispatches/{id}/post, …):
/// the row version from the last read (BR-GEN-06) and, for reject/cancel/close/reverse, the reason (≤ 500).
/// Shared by purchasing and sales controllers.
/// </summary>
public sealed record DocumentActionRequest
{
    public byte[]? RowVersion { get; init; }
    public string? Reason { get; init; }
}
