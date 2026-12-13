using StockFlow.Application.Transfers.Contracts;
using StockFlow.Web.Services;

namespace StockFlow.Web.Components.Pages.Transfers;

/// <summary>Display texts for transfer screens (formatting only).</summary>
public static class TransferLabels
{
    public static string Step(DateTime? at, string? by, Application.Common.IBusinessClock clock) =>
        at is null ? "—" : $"{Fmt.Date(at, clock)} · {by}";

    /// <summary>"SKU-2040 · 4 ROLL short: 4 rolls crushed in transit".</summary>
    public static string Shortfall(TransferLineDto l) =>
        $"{l.Sku} · {Fmt.Qty(l.Variance)} {l.UnitCode} short" + (string.IsNullOrWhiteSpace(l.VarianceReason) ? "" : $": {l.VarianceReason}");
}
