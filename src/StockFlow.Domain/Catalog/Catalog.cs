using StockFlow.Domain.Common;

namespace StockFlow.Domain.Catalog;

/// <summary>catalog.Category — at most two levels (BR-MD-04); name unique within parent.</summary>
public class Category : VersionedEntity, IActivatable
{
    public int CategoryId { get; set; }
    public string Name { get; set; } = "";
    public int? ParentCategoryId { get; set; }
    public Category? ParentCategory { get; set; }
    public List<Category> SubCategories { get; set; } = [];
    public bool IsActive { get; set; } = true;
}

/// <summary>catalog.UnitOfMeasure.</summary>
public class UnitOfMeasure : VersionedEntity, IActivatable
{
    public int UnitOfMeasureId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool AllowsDecimal { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>catalog.Product.</summary>
public class Product : VersionedEntity, IActivatable
{
    public int ProductId { get; set; }
    /// <summary>Upper-case, unique; locked once <see cref="HasTransactions"/> (BR-MD-01).</summary>
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int CategoryId { get; set; }
    public Category? Category { get; set; }
    public int UnitOfMeasureId { get; set; }
    public UnitOfMeasure? UnitOfMeasure { get; set; }
    public string? Barcode { get; set; }
    public decimal MinimumStock { get; set; }
    public decimal? DefaultPurchasePrice { get; set; }
    public decimal? DefaultSalesPrice { get; set; }
    /// <summary>Written only by the posting service (BR-COST-01).</summary>
    public decimal AverageCost { get; set; }
    /// <summary>Set by the first posting.</summary>
    public bool HasTransactions { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>catalog.Warehouse.</summary>
public class Warehouse : VersionedEntity, IActivatable
{
    public int WarehouseId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string AddressLine1 { get; set; } = "";
    public string? AddressLine2 { get; set; }
    public string City { get; set; } = "";
    public string? Region { get; set; }
    public string? PostalCode { get; set; }
    public string Country { get; set; } = "";
    public string? ContactPerson { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>catalog.Supplier.</summary>
public class Supplier : VersionedEntity, IActivatable
{
    public int SupplierId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ContactPerson { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }
    public string? PostalCode { get; set; }
    public string? Country { get; set; }
    public string? TaxIdentifier { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>catalog.Customer — one billing and one shipping address.</summary>
public class Customer : VersionedEntity, IActivatable
{
    public int CustomerId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ContactPerson { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? BillingAddressLine1 { get; set; }
    public string? BillingAddressLine2 { get; set; }
    public string? BillingCity { get; set; }
    public string? BillingRegion { get; set; }
    public string? BillingPostalCode { get; set; }
    public string? BillingCountry { get; set; }
    public string? ShippingAddressLine1 { get; set; }
    public string? ShippingAddressLine2 { get; set; }
    public string? ShippingCity { get; set; }
    public string? ShippingRegion { get; set; }
    public string? ShippingPostalCode { get; set; }
    public string? ShippingCountry { get; set; }
    public bool IsActive { get; set; } = true;
}
