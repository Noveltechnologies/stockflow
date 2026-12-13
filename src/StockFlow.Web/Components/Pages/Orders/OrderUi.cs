using System.Globalization;
using System.Text;
using Microsoft.JSInterop;
using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Domain.Common;
using StockFlow.Domain.Workflows;
using StockFlow.Web.Components.Shared;
using StockFlow.Web.Services;

namespace StockFlow.Web.Components.Pages.Orders;

/// <summary>Helpers shared by the purchasing and sales pages (presentation only; no business rules, UI-R2).</summary>
public static class OrderUi
{
    /// <summary>Purchase order ActionBar: order and labels as in the S-31 mockup (Print, Short-close, Receive goods).</summary>
    public static readonly IReadOnlyList<ActionDefinition> PurchaseOrderActions =
    [
        new(OrderDocumentActions.Print, "Print"),
        new(DocumentActions.Edit, "Edit"),
        new(DocumentActions.Delete, "Delete", Destructive: true),
        new(DocumentActions.Cancel, "Cancel order", Destructive: true),
        new(DocumentActions.Reject, "Reject", Destructive: true),
        new(DocumentActions.Close, "Short-close"),
        new(DocumentActions.Submit, "Submit"),
        new(DocumentActions.Approve, "Approve"),
        new(DocumentActions.CreateReceipt, "Receive goods"),
    ];

    public static readonly IReadOnlyList<ActionDefinition> SalesOrderActions =
    [
        new(DocumentActions.Edit, "Edit"),
        new(DocumentActions.Delete, "Delete", Destructive: true),
        new(DocumentActions.Cancel, "Cancel order", Destructive: true),
        new(DocumentActions.Close, "Short-close"),
        new(DocumentActions.Confirm, "Confirm and reserve"),
        new(DocumentActions.CreateDispatch, "Dispatch goods"),
    ];

    public static IReadOnlyList<ActionDefinition> PostedDocumentActions(string printLabel) =>
    [
        new(OrderDocumentActions.Print, printLabel),
        new(DocumentActions.Edit, "Edit"),
        new(DocumentActions.Delete, "Delete", Destructive: true),
        new(DocumentActions.Reverse, "Reverse", Destructive: true),
        new(DocumentActions.Post, "Post"),
    ];

    /// <summary>The primary button: the first of these the server allows.</summary>
    public static string? PrimaryOf(IReadOnlyList<string> allowed, params string[] preference) => preference.FirstOrDefault(allowed.Contains);

    public static async Task DownloadAsync(IJSRuntime js, string fileName, string contentType, byte[] content)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./js/orders.js");
        await module.InvokeVoidAsync("downloadFile", fileName, contentType, Convert.ToBase64String(content));
    }

    public static Task DownloadPdfAsync(IJSRuntime js, string documentNumber, byte[] pdf) =>
        DownloadAsync(js, $"{documentNumber}.pdf", "application/pdf", pdf);

    /// <summary>CSV export of list rows (fetches every page through the same list service call).</summary>
    public static async Task ExportCsvAsync<T>(IJSRuntime js, string fileName, Func<PageRequest, Task<PagedResult<T>>> load, string? sort, string? search,
        IReadOnlyList<(string Header, Func<T, string> Value)> columns)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", columns.Select(c => Csv(c.Header))));
        for (var page = 1; page <= 100; page++)
        {
            var result = await load(new PageRequest(page, PageRequest.MaxPageSize, sort, search));
            foreach (var row in result.Items) sb.AppendLine(string.Join(",", columns.Select(c => Csv(c.Value(row)))));
            if (page >= result.TotalPages) break;
        }
        await DownloadAsync(js, fileName, "text/csv", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray());
    }

    private static string Csv(string value) => value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    public static string CsvNumber(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>A picker value for an existing document line (the picker shows "SKU · name").</summary>
    public static ProductLookupDto ProductRef(int productId, string sku, string name, string unit, bool allowsDecimal, decimal? available = null) =>
        new(productId, sku, name, null, 0, unit, allowsDecimal, null, null, null, available);

    public static DateTime? ToDateTime(DateOnly? date) => date?.ToDateTime(TimeOnly.MinValue);

    public static DateOnly? ToDateOnly(DateTime? date) => date is { } d ? DateOnly.FromDateTime(d) : null;

    /// <summary>"Priya Nair · 2 Dec" (who · when) for key facts.</summary>
    public static string WhoWhen(string? name, DateTime? utc, IBusinessClock clock) =>
        name is null ? "—" : utc is { } t ? $"{name} · {clock.ToBusinessDate(t).ToString("d MMM", Fmt.Culture)}" : name;

    /// <summary>First message for a field path from a validation/business error (case-insensitive), or null.</summary>
    public static string? FieldError(IReadOnlyDictionary<string, string[]> errors, string field) =>
        errors.TryGetValue(field, out var messages) && messages.Length > 0 ? string.Join(" ", messages) : null;

    /// <summary>Messages under order lines for errors keyed "lines[i].…" (i = position in the request).</summary>
    public static void ApplyLineErrors(IReadOnlyDictionary<string, string[]> errors, IReadOnlyList<LineItemModel> requestLines)
    {
        foreach (var line in requestLines) line.Error = null;
        for (var i = 0; i < requestLines.Count; i++)
        {
            var messages = errors.Where(e => e.Key.StartsWith($"lines[{i}]", StringComparison.OrdinalIgnoreCase)).SelectMany(e => e.Value).ToList();
            if (messages.Count > 0) requestLines[i].Error = string.Join(" ", messages);
        }
    }

    /// <summary>Short lines of an insufficient_stock error (null for other errors).</summary>
    public static IReadOnlyList<InsufficientStockLine>? ShortLines(Exception ex) =>
        ex is DomainException { Code: ErrorCodes.InsufficientStock, Details: IReadOnlyList<InsufficientStockLine> lines } ? lines : null;

    public static string Address(StockFlow.Application.Sales.Contracts.ShippingAddressDto a) =>
        string.Join(Environment.NewLine, new[]
        {
            a.AddressLine1, a.AddressLine2, a.City,
            string.Join(" · ", new[] { a.Region, a.PostalCode, a.Country }.Where(s => !string.IsNullOrWhiteSpace(s))),
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
