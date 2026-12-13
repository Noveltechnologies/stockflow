using StockFlow.Domain.Common;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Sales;

namespace StockFlow.Web.Mocks;

/// <summary>
/// In-memory state behind the order mocks (one per process). Documents are the real domain entities, so status
/// transitions, totals (TotalsCalculator) and rule checks (invalid_transition, self_approval, reasons) behave exactly
/// as the domain does. Every operation takes <see cref="Gate"/>.
/// </summary>
public sealed partial class OrdersMockStore
{
    private long _version;
    private int _nextId = 5000;
    private readonly Dictionary<string, int> _numbers = new();

    public OrdersMockStore(MockCatalog catalog, TimeProvider time)
    {
        Catalog = catalog;
        Time = time;
        foreach (var p in MockCatalog.Products) Products[p.Id] = p;
        foreach (var s in MockCatalog.Suppliers) Suppliers[s.Id] = s;
        foreach (var c in MockCatalog.Customers) Customers[c.Id] = c;
        Seed();
    }

    public object Gate { get; } = new();
    public MockCatalog Catalog { get; }
    public TimeProvider Time { get; }

    public List<PurchaseOrder> PurchaseOrders { get; } = [];
    public List<GoodsReceipt> Receipts { get; } = [];
    public List<SalesOrder> SalesOrders { get; } = [];
    public List<SalesDispatch> Dispatches { get; } = [];

    /// <summary>Products, suppliers and customers known to the mocks: the catalogue plus real ones used on a document.</summary>
    public Dictionary<int, MockProduct> Products { get; } = new();
    public Dictionary<int, MockPartner> Suppliers { get; } = new();
    public Dictionary<int, MockPartner> Customers { get; } = new();

    /// <summary>On hand per (product, warehouse). Reserved is derived from sales order reservations.</summary>
    public Dictionary<(int ProductId, int WarehouseId), decimal> OnHand { get; } = new();

    /// <summary>Who rejected a PO and when (the table has no columns for it; the real service reads the audit log).</summary>
    public Dictionary<int, (Guid By, DateTime At)> Rejections { get; } = new();

    /// <summary>Stock posting id per posted goods receipt / dispatch id.</summary>
    public Dictionary<int, int> ReceiptPostings { get; } = new();
    public Dictionary<int, int> DispatchPostings { get; } = new();

    /// <summary>Idempotency-Key → (operation, document id).</summary>
    public Dictionary<Guid, (string Operation, int Id)> IdempotencyKeys { get; } = new();

    public DateTime UtcNow => DateTime.SpecifyKind(Time.GetUtcNow().UtcDateTime, DateTimeKind.Utc);
    public DateOnly Today => DateOnly.FromDateTime(UtcNow);

    public int NextId() => ++_nextId;

    public string NextNumber(string prefix)
    {
        var key = $"{prefix}-{Today.Year}";
        _numbers[key] = _numbers.TryGetValue(key, out var n) ? n + 1 : 1;
        return $"{key}-{_numbers[key]:00000}";
    }

    /// <summary>Sets the next sequence so new documents continue after the seeded numbers.</summary>
    private void SetSequence(string prefix, int last) => _numbers[$"{prefix}-{Today.Year}"] = last;

    /// <summary>New row version and modified stamp after a change (BR-GEN-06).</summary>
    public void Touch(VersionedEntity entity, Guid? by = null)
    {
        entity.RowVersion = BitConverter.GetBytes(++_version);
        if (by is not null)
        {
            entity.ModifiedAt = UtcNow;
            entity.ModifiedBy = by;
        }
    }

    public decimal Reserved(int productId, int warehouseId) =>
        SalesOrders.Where(s => s.WarehouseId == warehouseId).SelectMany(s => s.Items).Where(i => i.ProductId == productId).Sum(i => i.QuantityReserved);

    public decimal OnHandOf(int productId, int warehouseId) => OnHand.GetValueOrDefault((productId, warehouseId));

    public decimal Available(int productId, int warehouseId) => OnHandOf(productId, warehouseId) - Reserved(productId, warehouseId);

    public void AddStock(int productId, int warehouseId, decimal quantity) =>
        OnHand[(productId, warehouseId)] = OnHandOf(productId, warehouseId) + quantity;

    public MockProduct ProductInfo(int productId) =>
        Products.TryGetValue(productId, out var p) ? p : new MockProduct(productId, $"#{productId}", "Unknown product", "PCS", true, 0, 0);

    public string WarehouseName(int id) => Catalog.Warehouse(id)?.Name ?? $"Warehouse {id}";
    public string WarehouseCode(int id) => Catalog.Warehouse(id)?.Code ?? "";
    public MockPartner SupplierInfo(int id) => Suppliers.TryGetValue(id, out var s) ? s : new MockPartner(id, "", $"Supplier {id}");
    public MockPartner CustomerInfo(int id) => Customers.TryGetValue(id, out var c) ? c : new MockPartner(id, "", $"Customer {id}");
}
