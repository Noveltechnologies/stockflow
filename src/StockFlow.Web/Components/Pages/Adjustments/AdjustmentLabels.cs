using StockFlow.Domain.Enums;
using StockFlow.Web.Services;

namespace StockFlow.Web.Components.Pages.Adjustments;

/// <summary>Display texts for adjustment enums and signed values (formatting only).</summary>
public static class AdjustmentLabels
{
    public static string Reason(AdjustmentReason reason) => reason switch
    {
        AdjustmentReason.OpeningStock => "Opening stock",
        AdjustmentReason.CountCorrection => "Count correction",
        AdjustmentReason.Damaged => "Damaged",
        AdjustmentReason.Expired => "Expired",
        AdjustmentReason.LostOrStolen => "Lost or stolen",
        AdjustmentReason.Found => "Found",
        AdjustmentReason.CustomerReturn => "Customer return",
        AdjustmentReason.SupplierReturn => "Supplier return",
        AdjustmentReason.Other => "Other",
        _ => reason.ToString(),
    };

    public static string Mode(AdjustmentLineMode mode) => mode == AdjustmentLineMode.Counted ? "Counted quantity" : "Change";

    /// <summary>"+13.50", "−6.00", "0.00".</summary>
    public static string SignedMoney(decimal value) =>
        value > 0 ? "+" + Fmt.Money(value) : value < 0 ? "−" + Fmt.Money(-value) : Fmt.Money(0m);

    public static string SignedQty(decimal? value) => value is { } v ? Fmt.SignedQty(v) : "";

    /// <summary>CSS class colouring a signed number (text stays readable without colour).</summary>
    public static string SignClass(decimal? value) => value > 0 ? "sf-positive" : value < 0 ? "sf-negative" : "";
}
