using StockFlow.Application.Common;
using StockFlow.Application.Reports;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Admin;

/// <summary>
/// Reports R01–R12 (S-39/S-40, M8-02/M8-03). GET /reports/{code}?format=json|csv|xlsx with warehouseId, from, to
/// (business dates yyyy-MM-dd) and the report's own filters as query parameters. JSON: Reports.View; CSV/Excel:
/// Reports.Export (full result up to 100,000 rows).
/// </summary>
[Route(RoutePrefix + "reports")]
[HasPermission(Permissions.ReportsView)]
public sealed class ReportsController(IReportService reports) : ApiControllerBase
{
    [HttpGet]
    public IActionResult Catalog() => OkEnvelope(reports.GetCatalog());

    [HttpGet("{code}/definition")]
    public IActionResult Definition(string code) => OkEnvelope(reports.GetDefinition(code));

    [HttpGet("{code}")]
    public async Task<IActionResult> Run(string code, [FromQuery] string? format, CancellationToken ct)
    {
        var filter = ReportFilter.FromQuery(Request.Query.Select(q => new KeyValuePair<string, string?>(q.Key, q.Value.ToString())));
        if (string.IsNullOrEmpty(format) || format.Equals("json", StringComparison.OrdinalIgnoreCase))
            return OkEnvelope(ToJson(await reports.RunAsync(code, filter, ct)));
        var file = await reports.ExportAsync(code, filter, ParseExportFormat(format), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    public static ExportFormat ParseExportFormat(string? format) => format?.ToLowerInvariant() switch
    {
        "csv" => ExportFormat.Csv,
        "xlsx" or "excel" => ExportFormat.Xlsx,
        _ => throw AppException.Validation("format", "Use format=json, csv or xlsx."),
    };

    /// <summary>JSON shape: columns plus rows as objects keyed by column key, with a "rowKind" (data/subtotal/total).</summary>
    public sealed record ReportJson(IReadOnlyList<ReportColumn> Columns, IReadOnlyList<Dictionary<string, object?>> Rows, int TotalRowCount, bool Truncated);

    private static ReportJson ToJson(ReportResult result) => new(result.Columns,
        result.Rows.Select(r =>
        {
            var d = new Dictionary<string, object?> { ["rowKind"] = r.Kind.ToString().ToLowerInvariant() };
            for (var i = 0; i < result.Columns.Count; i++) d[result.Columns[i].Key] = i < r.Values.Length ? r.Values[i] : null;
            return d;
        }).ToList(), result.TotalRowCount, result.Truncated);
}
