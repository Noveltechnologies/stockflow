using StockFlow.Application.Common;

namespace StockFlow.Application.MasterData.Partners;

public sealed record PartnerFilter
{
    public ActiveFilter Status { get; init; } = ActiveFilter.All;
}

/// <summary>Supplier list row (S-15). OpenPurchaseOrders counts open POs in the user's scope (null without PurchaseOrders.View).</summary>
public sealed record SupplierListItemDto
{
    public int SupplierId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? City { get; init; }
    public string? TaxIdentifier { get; init; }
    public int? OpenPurchaseOrders { get; init; }
    public bool IsActive { get; init; }
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record SupplierDto : IHasAllowedActions
{
    public int SupplierId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? City { get; init; }
    public string? Region { get; init; }
    public string? PostalCode { get; init; }
    public string? Country { get; init; }
    public string? TaxIdentifier { get; init; }
    public bool IsActive { get; init; }
    public int? OpenPurchaseOrders { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record SupplierSaveRequest
{
    public string? Code { get; init; }
    public string? Name { get; init; }
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? City { get; init; }
    public string? Region { get; init; }
    public string? PostalCode { get; init; }
    public string? Country { get; init; }
    public string? TaxIdentifier { get; init; }
    public byte[]? RowVersion { get; init; }
}

/// <summary>Customer list row (S-17). OpenSalesOrders counts open SOs in the user's scope (null without SalesOrders.View).</summary>
public sealed record CustomerListItemDto
{
    public int CustomerId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? BillingCity { get; init; }
    public int? OpenSalesOrders { get; init; }
    public bool IsActive { get; init; }
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record CustomerDto : IHasAllowedActions
{
    public int CustomerId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? BillingAddressLine1 { get; init; }
    public string? BillingAddressLine2 { get; init; }
    public string? BillingCity { get; init; }
    public string? BillingRegion { get; init; }
    public string? BillingPostalCode { get; init; }
    public string? BillingCountry { get; init; }
    public string? ShippingAddressLine1 { get; init; }
    public string? ShippingAddressLine2 { get; init; }
    public string? ShippingCity { get; init; }
    public string? ShippingRegion { get; init; }
    public string? ShippingPostalCode { get; init; }
    public string? ShippingCountry { get; init; }
    public bool IsActive { get; init; }
    public int? OpenSalesOrders { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public string Status => MasterDataRules.StatusLabel(IsActive);

    /// <summary>True when the shipping address equals the billing address (the form's "Same as billing").</summary>
    public bool ShippingSameAsBilling =>
        ShippingAddressLine1 == BillingAddressLine1 && ShippingAddressLine2 == BillingAddressLine2 && ShippingCity == BillingCity
        && ShippingRegion == BillingRegion && ShippingPostalCode == BillingPostalCode && ShippingCountry == BillingCountry;
}

/// <summary>Customer create/update body. With <see cref="ShippingSameAsBilling"/> the server copies the billing address.</summary>
public sealed record CustomerSaveRequest
{
    public string? Code { get; init; }
    public string? Name { get; init; }
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? BillingAddressLine1 { get; init; }
    public string? BillingAddressLine2 { get; init; }
    public string? BillingCity { get; init; }
    public string? BillingRegion { get; init; }
    public string? BillingPostalCode { get; init; }
    public string? BillingCountry { get; init; }
    public bool ShippingSameAsBilling { get; init; }
    public string? ShippingAddressLine1 { get; init; }
    public string? ShippingAddressLine2 { get; init; }
    public string? ShippingCity { get; init; }
    public string? ShippingRegion { get; init; }
    public string? ShippingPostalCode { get; init; }
    public string? ShippingCountry { get; init; }
    public byte[]? RowVersion { get; init; }
}

/// <summary>Purchase/sales order of a partner (detail tab, GET /suppliers/{id}/purchase-orders, /customers/{id}/sales-orders).</summary>
public sealed record PartnerOrderListItemDto
{
    public int Id { get; init; }
    public string Number { get; init; } = "";
    public DateOnly OrderDate { get; init; }
    public DateOnly? DueDate { get; init; }
    public string WarehouseName { get; init; } = "";
    public string Status { get; init; } = "";
    public byte StatusValue { get; init; }
    public bool IsOpen { get; init; }
    public decimal GrandTotal { get; init; }
    public string Url { get; init; } = "";
}
