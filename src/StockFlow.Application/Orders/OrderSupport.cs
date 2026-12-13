using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Orders;

/// <summary>Product facts needed to validate and display an order line.</summary>
internal sealed record OrderProductRef(int ProductId, string Sku, string Name, string UnitCode, bool AllowsDecimal, bool IsActive);

/// <summary>A priced order line from a PO or SO save request (BR-PUR-02, BR-SAL-01).</summary>
internal sealed record PricedLineInput(int? LineId, int ProductId, decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal? TaxRatePercent);

/// <summary>
/// Collects field errors for order saves: plain validation errors (400 validation_failed) and inactive references
/// (422 inactive_reference, BR-PUR-01/02, BR-SAL-01). If both occur, one validation_failed carries all of them.
/// </summary>
internal sealed class OrderValidation
{
    private readonly List<FieldError> _errors = [];
    private readonly List<FieldError> _inactive = [];
    private string? _firstInactiveName;

    public void Add(string field, string detail) => _errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, detail));

    public void Inactive(string field, string name)
    {
        _firstInactiveName ??= name;
        _inactive.Add(new FieldError(ErrorCodes.InactiveReference, field, $"{name} is inactive and can't be used."));
    }

    public void MaxLength(string field, string? value, string label, int max)
    {
        if (value is not null && value.Trim().Length > max) Add(field, $"{label} can be at most {max} characters.");
    }

    /// <summary>BR-GEN-07: &gt; 0, at most 4 decimals, whole numbers when the unit disallows decimals.</summary>
    public void Quantity(string field, decimal value, bool allowsDecimal)
    {
        if (value <= 0) Add(field, "Quantity must be greater than 0.");
        else if (decimal.Round(value, 4) != value) Add(field, "Quantity can have at most 4 decimals.");
        else if (!allowsDecimal && decimal.Truncate(value) != value) Add(field, "This unit accepts whole numbers only.");
    }

    public void ThrowIfAny()
    {
        if (_errors.Count > 0) throw AppException.Validation([.. _errors, .. _inactive]);
        if (_inactive.Count > 0)
            throw new AppException(ErrorCodes.InactiveReference,
                _inactive.Count == 1 ? $"{_firstInactiveName} is inactive and can't be used." : "Some records on this document are inactive and can't be used.",
                _inactive.ToList(), new InactiveReferenceDetails(_firstInactiveName!));
    }
}

internal static class OrderSupport
{
    /// <summary>Stale row version → 409 version_conflict now; also set as original value so a concurrent write fails at SaveChanges.</summary>
    public static void CheckVersion<T>(IStockFlowDbContext db, T entity, byte[]? rowVersion) where T : VersionedEntity
    {
        if (rowVersion is null || rowVersion.Length == 0) throw AppException.Validation("rowVersion", "rowVersion is required.");
        if (!entity.RowVersion.AsSpan().SequenceEqual(rowVersion)) throw AppException.VersionConflict();
        db.SetOriginalRowVersion(entity, rowVersion);
    }

    /// <summary>Full names of users by id (missing ids → "System" for the system user, else "Unknown user").</summary>
    public static async Task<Dictionary<Guid, string>> NamesAsync(IStockFlowDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var set = ids.Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        var names = set.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking().Where(u => set.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        foreach (var id in set.Where(i => !names.ContainsKey(i)))
            names[id] = id == SystemUser.Id ? "System" : "Unknown user";
        return names;
    }

    public static string Name(this Dictionary<Guid, string> names, Guid id) => names.TryGetValue(id, out var n) ? n : "";

    public static string? Name(this Dictionary<Guid, string> names, Guid? id) => id is { } g ? names.Name(g) : null;

    /// <summary>part / whole × 100, 0–100, 0 decimals.</summary>
    public static decimal Percent(decimal part, decimal whole) =>
        whole <= 0 ? 0 : Math.Round(Math.Min(100m, part / whole * 100m), 0, MidpointRounding.AwayFromZero);

    /// <summary>"SKU-2201 × 6,000" for one line, "2 lines · 920 units" otherwise.</summary>
    public static string LinesSummary(IReadOnlyList<(string Sku, decimal Quantity)> lines) =>
        lines.Count == 1
            ? $"{lines[0].Sku} × {Documents.PdfFormat.Qty(lines[0].Quantity)}"
            : $"{lines.Count} lines · {Documents.PdfFormat.Qty(lines.Sum(l => l.Quantity))} units";

    /// <summary>BR-PUR-07: ordered × (1 + tolerance %) − received, not below 0, 4 decimals.</summary>
    public static decimal MaxReceivable(decimal ordered, decimal received, decimal tolerancePercent) =>
        Math.Max(0, Math.Round(ordered * (1 + tolerancePercent / 100m), 4, MidpointRounding.ToZero) - received);

    /// <summary>UTC bounds [from 00:00, to+1 00:00) of business dates, for filtering UTC timestamps.</summary>
    public static (DateTime? From, DateTime? To) UtcRange(IBusinessClock clock, DateOnly? from, DateOnly? to) =>
        (from is { } f ? clock.StartOfBusinessDayUtc(f) : null, to is { } t ? clock.StartOfBusinessDayUtc(t.AddDays(1)) : null);

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static async Task<Dictionary<int, OrderProductRef>> ProductsAsync(IStockFlowDbContext db, IEnumerable<int> ids, CancellationToken ct)
    {
        var set = ids.Distinct().ToList();
        if (set.Count == 0) return [];
        return await db.Products.AsNoTracking().Where(p => set.Contains(p.ProductId))
            .Select(p => new OrderProductRef(p.ProductId, p.Sku, p.Name, p.UnitOfMeasure!.Code, p.UnitOfMeasure.AllowsDecimal, p.IsActive))
            .ToDictionaryAsync(p => p.ProductId, ct);
    }

    /// <summary>
    /// Line rules shared by purchase and sales orders: at least one line, product exists and is active, one line per
    /// product, quantity (BR-GEN-07), unit price ≥ 0 with 4 decimals, discount and tax 0–100 %. Field names lines[i].x.
    /// </summary>
    public static async Task<Dictionary<int, OrderProductRef>> ValidateLinesAsync(IStockFlowDbContext db, IReadOnlyList<PricedLineInput> lines,
        OrderValidation v, CancellationToken ct)
    {
        var products = await ProductsAsync(db, lines.Select(l => l.ProductId), ct);
        if (lines.Count == 0) v.Add("lines", "Add at least one line.");
        var seen = new HashSet<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (!products.TryGetValue(l.ProductId, out var p))
            {
                v.Add($"lines[{i}].productId", "Choose a product.");
                continue;
            }
            if (!p.IsActive) v.Inactive($"lines[{i}].productId", $"Product {p.Sku}");
            if (!seen.Add(l.ProductId)) v.Add($"lines[{i}].productId", $"{p.Sku} is already on this order.");
            v.Quantity($"lines[{i}].quantity", l.Quantity, p.AllowsDecimal);
            if (l.UnitPrice < 0) v.Add($"lines[{i}].unitPrice", "Price can't be negative.");
            else if (decimal.Round(l.UnitPrice, 4) != l.UnitPrice) v.Add($"lines[{i}].unitPrice", "Price can have at most 4 decimals.");
            if (l.DiscountPercent is < 0 or > 100) v.Add($"lines[{i}].discountPercent", "Discount must be between 0 and 100.");
            if (l.TaxRatePercent is < 0 or > 100) v.Add($"lines[{i}].taxRatePercent", "Tax rate must be between 0 and 100.");
        }
        return products;
    }
}
