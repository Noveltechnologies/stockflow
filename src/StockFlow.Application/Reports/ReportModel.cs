using System.Globalization;
using System.Linq.Expressions;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.Application.Reports;

public enum ReportColumnType { Text, Integer, Quantity, Money, Price, Percent, Date, DateTime }

public enum ReportRowKind { Data, Subtotal, Total }

public enum ReportGroup { Stock, MovementsAndDocuments, Control }

public enum ExportFormat { Csv, Xlsx }

/// <param name="Key">camelCase key, also the JSON property of the row.</param>
public sealed record ReportColumn(string Key, string Label, ReportColumnType Type = ReportColumnType.Text);

/// <summary>One result row: values aligned with the report's columns (UTC DateTime for DateTime columns, DateOnly for Date).</summary>
public sealed record ReportRow(object?[] Values, ReportRowKind Kind = ReportRowKind.Data);

/// <param name="Rows">Rows to show (data, subtotal and total rows).</param>
/// <param name="TotalRowCount">Data rows in the full result.</param>
/// <param name="Truncated">True when only the first rows are shown on screen (S-40: 1,000).</param>
public sealed record ReportResult(IReadOnlyList<ReportColumn> Columns, IReadOnlyList<ReportRow> Rows, int TotalRowCount, bool Truncated);

public sealed record ExportFile(byte[] Content, string ContentType, string FileName);

public enum ReportFilterKind { Category, Product, Supplier, Customer, User, Warehouse, Select, Bool }

public sealed record ReportFilterOption(string Value, string Label);

/// <param name="Key">Query-string key, e.g. "categoryId".</param>
/// <param name="Options">For <see cref="ReportFilterKind.Select"/>: fixed options (statuses, reasons, types).</param>
/// <param name="DefaultValue">Applied when the key is absent (e.g. "true" for "Active only").</param>
public sealed record ReportFilterDefinition(string Key, string Label, ReportFilterKind Kind, IReadOnlyList<ReportFilterOption>? Options = null,
    string? DefaultValue = null);

/// <summary>
/// Filters of one run: warehouse (within scope) and business-date range for every report, plus the report's own
/// filters by key. Bound from the query string in the API and from URL state in the viewer (UI-R7).
/// </summary>
public sealed class ReportFilter
{
    public int? WarehouseId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public IReadOnlyDictionary<string, string?> Values { get; init; } = new Dictionary<string, string?>();

    public string? Get(string key) => Values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    public int? GetInt(string key) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

    public Guid? GetGuid(string key) => Guid.TryParse(Get(key), out var g) ? g : null;

    public bool? GetBool(string key) => Get(key) is { } s ? s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" : null;

    public TEnum? GetEnum<TEnum>(string key) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(Get(key), ignoreCase: true, out var e) && Enum.IsDefined(e) ? e : null;

    /// <summary>Builds a filter from query-string style values (warehouseId, from, to and the report's keys).</summary>
    public static ReportFilter FromQuery(IEnumerable<KeyValuePair<string, string?>> query)
    {
        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in query) dict[k] = v;
        return new ReportFilter
        {
            WarehouseId = int.TryParse(dict.GetValueOrDefault("warehouseId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) ? w : null,
            From = ParseDate(dict.GetValueOrDefault("from")),
            To = ParseDate(dict.GetValueOrDefault("to")),
            Values = dict,
        };
    }

    public static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

/// <summary>What a report needs to run: the database (read-only use), the user (scope) and the business clock.</summary>
public sealed class ReportContext(IStockFlowDbContext db, ICurrentUser user, IBusinessClock clock)
{
    public IStockFlowDbContext Db { get; } = db;
    public ICurrentUser User { get; } = user;
    public IBusinessClock Clock { get; } = clock;

    /// <summary>Rows within the user's warehouse scope and, when chosen, the one warehouse of the filter.</summary>
    public IQueryable<T> InWarehouse<T>(IQueryable<T> query, ReportFilter filter, Expression<Func<T, int>> warehouseId)
    {
        query = query.InScope(User, warehouseId);
        if (filter.WarehouseId is not { } wid) return query;
        var body = Expression.Equal(warehouseId.Body, Expression.Constant(wid));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, warehouseId.Parameters));
    }

    /// <summary>UTC bounds of the business-date range: [start of From, start of To + 1 day).</summary>
    public (DateTime? StartUtc, DateTime? EndUtc) Range(ReportFilter filter) =>
        (filter.From is { } f ? Clock.StartOfBusinessDayUtc(f) : null, filter.To is { } t ? Clock.StartOfBusinessDayUtc(t.AddDays(1)) : null);

    public async Task<Dictionary<Guid, string>> UserNamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (list.Count == 0) return [];
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToDictionaryAsync(
            Db.Users.Where(u => list.Contains(u.Id)), u => u.Id, u => u.FullName, ct);
    }
}

/// <summary>
/// A report (R01–R12). Implementations are discovered automatically: any non-abstract class implementing this
/// interface in the Application assembly with a public parameterless constructor (or registered in DI as IReport).
/// Reports only read StockTransaction / InventoryBalance / documents; they never write.
/// </summary>
public interface IReport
{
    string Code { get; }
    string Name { get; }
    /// <summary>One line on what the report answers (S-39 card).</summary>
    string Description { get; }
    ReportGroup Group { get; }
    /// <summary>Extra permission on top of Reports.View (R12: Inventory.OpeningStock).</summary>
    string Permission { get; }
    /// <summary>True when the report filters by business-date range.</summary>
    bool Dated { get; }
    IReadOnlyList<ReportColumn> Columns { get; }
    IReadOnlyList<ReportFilterDefinition> Filters { get; }
    /// <summary>Column keys summed in the totals row (empty: no totals row).</summary>
    IReadOnlyList<string> TotalColumns { get; }

    /// <summary>Returns at most <paramref name="maxRows"/> data rows (plus any subtotal rows), within the user's scope.</summary>
    Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext context, ReportFilter filter, int maxRows, CancellationToken cancellationToken);
}

public abstract class ReportBase : IReport
{
    public abstract string Code { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract ReportGroup Group { get; }
    public virtual string Permission => Permissions.ReportsView;
    public virtual bool Dated => false;
    public abstract IReadOnlyList<ReportColumn> Columns { get; }
    public virtual IReadOnlyList<ReportFilterDefinition> Filters => [];
    public virtual IReadOnlyList<string> TotalColumns => [];
    public abstract Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext context, ReportFilter filter, int maxRows, CancellationToken cancellationToken);

    protected static ReportFilterDefinition CategoryFilter => new("categoryId", "Category", ReportFilterKind.Category);
    protected static ReportFilterDefinition ProductFilter => new("productId", "Product", ReportFilterKind.Product);
    protected static ReportFilterDefinition SupplierFilter => new("supplierId", "Supplier", ReportFilterKind.Supplier);
    protected static ReportFilterDefinition CustomerFilter => new("customerId", "Customer", ReportFilterKind.Customer);

    protected static ReportFilterDefinition EnumFilter<TEnum>(string key, string label) where TEnum : struct, Enum =>
        new(key, label, ReportFilterKind.Select, Enum.GetValues<TEnum>().Select(e => new ReportFilterOption(e.ToString(), Domain.Enums.EnumDisplay.Label(e))).ToList());
}
