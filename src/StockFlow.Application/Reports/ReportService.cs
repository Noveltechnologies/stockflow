using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.Application.Reports;

public sealed record ReportDefinitionDto(
    string Code, string Name, string Description, ReportGroup Group, bool Dated, bool Available,
    IReadOnlyList<ReportColumn> Columns, IReadOnlyList<ReportFilterDefinition> Filters);

public sealed record ReportFilterOptionsDto(IReadOnlyDictionary<string, IReadOnlyList<ReportFilterOption>> Options);

/// <summary>
/// Report framework (S-39/S-40, M8-02/M8-03): catalogue, run (first 1,000 rows on screen, totals over the full
/// result) and CSV/Excel export of the full result up to 100,000 rows. Warehouse filter within scope (404 outside).
/// </summary>
public interface IReportService
{
    IReadOnlyList<ReportDefinitionDto> GetCatalog();
    ReportDefinitionDto GetDefinition(string code);
    Task<ReportFilterOptionsDto> GetFilterOptionsAsync(string code, CancellationToken cancellationToken = default);
    Task<ReportResult> RunAsync(string code, ReportFilter filter, CancellationToken cancellationToken = default);
    Task<ExportFile> ExportAsync(string code, ReportFilter filter, ExportFormat format, CancellationToken cancellationToken = default);

    public const int ScreenRowLimit = 1_000;
}

public sealed class ReportService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IBusinessClock clock, IServiceProvider services)
    : IReportService
{
    /// <summary>Catalogue entries shown even when no implementation is registered (R12 belongs to the posting module).</summary>
    private static readonly ReportDefinitionDto[] Placeholders =
    [
        new("R12", "Ledger reconciliation", "Does every balance equal the sum of its ledger rows?", ReportGroup.Control, false, false,
            [new("product", "Product"), new("warehouse", "Warehouse"), new("balanceOnHand", "Balance on hand", ReportColumnType.Quantity),
             new("ledgerSum", "Ledger sum", ReportColumnType.Quantity), new("difference", "Difference", ReportColumnType.Quantity)], []),
    ];

    private static readonly Dictionary<string, string> PlaceholderPermissions = new() { ["R12"] = Permissions.InventoryOpeningStock };

    private static readonly Lazy<IReadOnlyList<Type>> DiscoveredTypes = new(() => typeof(ReportService).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IReport).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
        .ToList());

    private IReadOnlyList<IReport>? _reports;

    private IReadOnlyList<IReport> Reports => _reports ??= DiscoveredTypes.Value.Select(t => (IReport)Activator.CreateInstance(t)!)
        .Concat(services.GetServices<IReport>())
        .GroupBy(r => r.Code, StringComparer.OrdinalIgnoreCase).Select(g => g.Last())
        .OrderBy(r => r.Code, StringComparer.Ordinal).ToList();

    public IReadOnlyList<ReportDefinitionDto> GetCatalog()
    {
        guard.Require(Permissions.ReportsView);
        var list = Reports.Where(r => user.HasPermission(r.Permission)).Select(ToDto).ToList();
        foreach (var p in Placeholders)
            if (list.All(r => !r.Code.Equals(p.Code, StringComparison.OrdinalIgnoreCase)) && user.HasPermission(PlaceholderPermissions[p.Code]))
                list.Add(p);
        return list.OrderBy(r => r.Code, StringComparer.Ordinal).ToList();
    }

    public ReportDefinitionDto GetDefinition(string code)
    {
        guard.Require(Permissions.ReportsView);
        var report = Find(code);
        if (report is not null)
        {
            guard.Require(report.Permission);
            return ToDto(report);
        }
        var placeholder = Placeholders.FirstOrDefault(p => p.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? throw AppException.NotFound("Report");
        guard.Require(PlaceholderPermissions[placeholder.Code]);
        return placeholder;
    }

    public async Task<ReportFilterOptionsDto> GetFilterOptionsAsync(string code, CancellationToken cancellationToken = default)
    {
        var report = Require(code);
        var options = new Dictionary<string, IReadOnlyList<ReportFilterOption>>();
        foreach (var f in report.Filters)
        {
            switch (f.Kind)
            {
                case ReportFilterKind.Select:
                    options[f.Key] = f.Options ?? [];
                    break;
                case ReportFilterKind.Bool:
                    options[f.Key] = [new("true", "Yes"), new("false", "No")];
                    break;
                case ReportFilterKind.Category:
                    var categories = await db.Categories.AsNoTracking()
                        .Select(c => new { c.CategoryId, c.Name, Parent = c.ParentCategory != null ? c.ParentCategory.Name : null }).ToListAsync(cancellationToken);
                    options[f.Key] = categories
                        .Select(c => new ReportFilterOption(c.CategoryId.ToString(), c.Parent is null ? c.Name : $"{c.Parent} › {c.Name}"))
                        .OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase).ToList();
                    break;
                case ReportFilterKind.User:
                    options[f.Key] = await db.Users.AsNoTracking().OrderBy(u => u.FullName)
                        .Select(u => new ReportFilterOption(u.Id.ToString(), u.FullName)).ToListAsync(cancellationToken);
                    break;
                case ReportFilterKind.Warehouse:
                    options[f.Key] = await db.Warehouses.AsNoTracking().InScope(user, w => w.WarehouseId).OrderBy(w => w.Name)
                        .Select(w => new ReportFilterOption(w.WarehouseId.ToString(), w.Name)).ToListAsync(cancellationToken);
                    break;
                case ReportFilterKind.Supplier:
                    options[f.Key] = await db.Suppliers.AsNoTracking().OrderBy(s => s.Name)
                        .Select(s => new ReportFilterOption(s.SupplierId.ToString(), s.Name)).ToListAsync(cancellationToken);
                    break;
                case ReportFilterKind.Customer:
                    options[f.Key] = await db.Customers.AsNoTracking().OrderBy(s => s.Name)
                        .Select(s => new ReportFilterOption(s.CustomerId.ToString(), s.Name)).ToListAsync(cancellationToken);
                    break;
            }
        }
        return new ReportFilterOptionsDto(options);
    }

    public async Task<ReportResult> RunAsync(string code, ReportFilter filter, CancellationToken cancellationToken = default)
    {
        var report = Require(code);
        var full = await RunFullAsync(report, filter, cancellationToken);
        return Shape(report, full, IReportService.ScreenRowLimit);
    }

    public async Task<ExportFile> ExportAsync(string code, ReportFilter filter, ExportFormat format, CancellationToken cancellationToken = default)
    {
        var report = Require(code);
        guard.Require(Permissions.ReportsExport);
        var full = await RunFullAsync(report, filter, cancellationToken);
        TabularExport.EnsureWithinCap(full.Count(r => r.Kind == ReportRowKind.Data));
        var result = Shape(report, full, int.MaxValue);
        return TabularExport.Write(result, format, $"{report.Code}-{report.Name.ToLowerInvariant().Replace(' ', '-')}-{clock.Today:yyyyMMdd}", report.Name, clock);
    }

    /// <summary>The first <paramref name="screenLimit"/> rows plus a totals row computed over every data row.</summary>
    public static ReportResult Shape(IReport report, IReadOnlyList<ReportRow> full, int screenLimit)
    {
        var dataCount = full.Count(r => r.Kind == ReportRowKind.Data);
        var rows = new List<ReportRow>();
        var shownData = 0;
        foreach (var row in full)
        {
            if (row.Kind == ReportRowKind.Data && shownData >= screenLimit) break;
            if (row.Kind == ReportRowKind.Data) shownData++;
            rows.Add(row);
        }
        if (report.TotalColumns.Count > 0 && dataCount > 0)
        {
            var values = new object?[report.Columns.Count];
            values[0] = "Total";
            for (var i = 0; i < report.Columns.Count; i++)
            {
                if (!report.TotalColumns.Contains(report.Columns[i].Key)) continue;
                values[i] = full.Where(r => r.Kind == ReportRowKind.Data).Sum(r => r.Values[i] is decimal d ? d : 0m);
            }
            rows.Add(new ReportRow(values, ReportRowKind.Total));
        }
        return new ReportResult(report.Columns, rows, dataCount, dataCount > shownData);
    }

    private async Task<IReadOnlyList<ReportRow>> RunFullAsync(IReport report, ReportFilter filter, CancellationToken cancellationToken)
    {
        if (filter.WarehouseId is { } wid) guard.RequireWarehouse(wid);
        if (filter.From is { } from && filter.To is { } to && from > to) throw AppException.Validation("to", "The end date must be on or after the start date.");
        return await report.RunAsync(new ReportContext(db, user, clock), filter, TabularExport.MaxExportRows + 1, cancellationToken);
    }

    private IReport Require(string code)
    {
        guard.Require(Permissions.ReportsView);
        var report = Find(code);
        if (report is null)
        {
            // Known but not implemented here (R12): permission first, then "not available".
            var placeholder = Placeholders.FirstOrDefault(p => p.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (placeholder is not null) guard.Require(PlaceholderPermissions[placeholder.Code]);
            throw AppException.NotFound("Report");
        }
        guard.Require(report.Permission);
        return report;
    }

    private IReport? Find(string code) => Reports.FirstOrDefault(r => r.Code.Equals(code, StringComparison.OrdinalIgnoreCase));

    private static ReportDefinitionDto ToDto(IReport r) => new(r.Code, r.Name, r.Description, r.Group, r.Dated, true, r.Columns, r.Filters);
}
