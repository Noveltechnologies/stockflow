using StockFlow.Application.Common;

namespace StockFlow.Application.Sales.Contracts;

/// <summary>
/// Sales orders (S-34..S-36; 02-workflows "Sales order"; BR-SAL-01..08). Stock is reserved at confirmation and only
/// then. Real implementation: <c>SalesOrderService</c>. Errors per method: docs/architecture/orders-contracts.md.
/// </summary>
public interface ISalesOrderService
{
    /// <summary>GET /sales-orders — SalesOrders.View; scoped to the user's warehouses.</summary>
    Task<PagedResult<SalesOrderListItemDto>> ListAsync(SalesOrderFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /sales-orders/{id} — SalesOrders.View.</summary>
    Task<SalesOrderDto> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>POST /sales-orders — SalesOrders.Create; new Draft, number allocated, shipping address copied if not given.</summary>
    Task<SalesOrderDto> CreateAsync(SalesOrderSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>PUT /sales-orders/{id} — SalesOrders.Create; Draft only.</summary>
    Task<SalesOrderDto> UpdateAsync(int id, SalesOrderSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>DELETE /sales-orders/{id} — SalesOrders.Create; Draft, by its creator.</summary>
    Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /sales-orders/{id}/confirm — SalesOrders.Confirm; Draft → Confirmed and every line reserved in one transaction
    /// (BR-SAL-03). Any line short → 422 insufficient_stock whose Details is the list of short lines
    /// (<see cref="StockFlow.Domain.Common.InsufficientStockLine"/> with LineId = SalesOrderLineId); nothing reserved.
    /// </summary>
    Task<SalesOrderDto> ConfirmAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /sales-orders/{id}/cancel — SalesOrders.Confirm; Draft/Confirmed with no dispatches; releases reservations.</summary>
    Task<SalesOrderDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);

    /// <summary>POST /sales-orders/{id}/close — SalesOrders.Confirm; short-close Partially Dispatched → Closed; releases the rest.</summary>
    Task<SalesOrderDto> CloseAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default);
}
