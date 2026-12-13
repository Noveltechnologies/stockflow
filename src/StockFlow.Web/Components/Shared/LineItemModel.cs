using StockFlow.Application.Lookups;
using StockFlow.Domain.Calculations;

namespace StockFlow.Web.Components.Shared;

/// <summary>One editable document line in <c>LineItemsEditor</c>. Map to/from your request DTO in the page.</summary>
public sealed class LineItemModel
{
    /// <summary>Existing line id when editing a saved document.</summary>
    public int? LineId { get; set; }
    public ProductLookupDto? Product { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }
    /// <summary>Row-level message (e.g. duplicate product).</summary>
    public string? Error { get; set; }

    /// <summary>Live preview only; saved values always come from the service (UI-R2).</summary>
    public LineAmounts Preview => TotalsCalculator.Line(Quantity ?? 0, UnitPrice ?? 0, DiscountPercent, TaxRatePercent);

    public bool IsEmpty => Product is null && Quantity is null && UnitPrice is null;
}

public enum LinePriceSource { None, Purchase, Sales }
