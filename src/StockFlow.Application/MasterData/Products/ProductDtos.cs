using StockFlow.Application.Common;

namespace StockFlow.Application.MasterData.Products;

/// <summary>Product list row (S-08). Stock totals are null without Inventory.View; they cover warehouses in the user's scope.</summary>
public sealed record ProductListItemDto
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Barcode { get; init; }
    public int CategoryId { get; init; }
    /// <summary>"Parent › Child" (or just the name for a top-level category).</summary>
    public string CategoryPath { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public decimal MinimumStock { get; init; }
    public decimal? TotalOnHand { get; init; }
    public decimal? TotalAvailable { get; init; }
    /// <summary>BR-INV-10: minimum &gt; 0 and available below minimum in at least one warehouse in scope.</summary>
    public bool IsLow { get; init; }
    public decimal AverageCost { get; init; }
    public bool IsActive { get; init; }
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record ProductFilter
{
    public int? CategoryId { get; init; }
    public ActiveFilter Status { get; init; } = ActiveFilter.Active;
    public bool LowStockOnly { get; init; }
}

/// <summary>Product detail / form data (S-09, S-10).</summary>
public sealed record ProductDto : IHasAllowedActions
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public int CategoryId { get; init; }
    public int? ParentCategoryId { get; init; }
    public string CategoryPath { get; init; } = "";
    public int UnitOfMeasureId { get; init; }
    public string UnitCode { get; init; } = "";
    public bool AllowsDecimal { get; init; }
    public string? Barcode { get; init; }
    public decimal MinimumStock { get; init; }
    public decimal? DefaultPurchasePrice { get; init; }
    public decimal? DefaultSalesPrice { get; init; }
    public decimal AverageCost { get; init; }
    /// <summary>SKU and unit are read-only once true (BR-MD-01, BR-MD-03).</summary>
    public bool HasTransactions { get; init; }
    public bool IsActive { get; init; }
    /// <summary>Total on hand in the user's scope (null without Inventory.View).</summary>
    public decimal? TotalOnHand { get; init; }
    /// <summary>BR-COST-06: Σ on hand × average cost, in scope (null without Inventory.View).</summary>
    public decimal? StockValue { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ModifiedAt { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

/// <summary>Create/update body (S-09). SKU is upper-cased on the server too. RowVersion required on update.</summary>
public sealed record ProductSaveRequest
{
    public string? Sku { get; init; }
    public string? Name { get; init; }
    public int CategoryId { get; init; }
    public int UnitOfMeasureId { get; init; }
    public string? Barcode { get; init; }
    public decimal MinimumStock { get; init; }
    public decimal? DefaultPurchasePrice { get; init; }
    public decimal? DefaultSalesPrice { get; init; }
    public string? Description { get; init; }
    public byte[]? RowVersion { get; init; }
}

/// <summary>Stock tab row (S-10): one per warehouse in scope.</summary>
public sealed record ProductStockRowDto(
    int WarehouseId, string WarehouseCode, string WarehouseName, decimal OnHand, decimal Reserved, decimal Available,
    decimal InTransitIncoming, decimal Minimum, bool IsLow);

/// <summary>Movements tab row (ledger, newest first).</summary>
public sealed record StockMovementDto(
    long StockTransactionId, DateTime TransactionDate, string TransactionType, string? DocumentNumber, string? DocumentUrl,
    int WarehouseId, string WarehouseName, decimal Quantity, decimal BalanceAfter, decimal UnitCost, bool IsReversal, string? UserName);

/// <summary>Open orders tab row: PO or SO line not yet complete.</summary>
public sealed record OpenOrderLineDto(
    string Kind, int DocumentId, string DocumentNumber, string DocumentUrl, string Status, DateOnly OrderDate, string PartnerName,
    string WarehouseName, decimal Ordered, decimal Completed, decimal Outstanding);
