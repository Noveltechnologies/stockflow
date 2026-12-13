using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;

namespace StockFlow.Application.MasterData.Categories;

/// <summary>One node of the two-level category tree (S-11). ProductCount = active products directly in this category.</summary>
public sealed record CategoryDto(
    int CategoryId, string Name, int? ParentCategoryId, string? ParentName, string Path, int Level, bool IsActive,
    int ProductCount, int SubCategoryCount, byte[] RowVersion, IReadOnlyList<string> AllowedActions) : IHasAllowedActions
{
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

/// <summary>Create/rename/move body. RowVersion is required on update.</summary>
public sealed record CategorySaveRequest(string? Name, int? ParentCategoryId, byte[]? RowVersion = null);

/// <summary>Category option for selects: "Parent › Child" path; only active categories whose parent is active.</summary>
public sealed record CategoryOptionDto(int CategoryId, string Name, int? ParentCategoryId, string Path, int Level);

public interface ICategoryService
{
    /// <summary>The whole tree as a flat list, each root followed by its sub-categories (MasterData.View).</summary>
    Task<IReadOnlyList<CategoryDto>> ListAsync(bool includeInactive = true, CancellationToken cancellationToken = default);
    Task<CategoryDto> GetAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>Active categories for the product form's two-level select (BR-MD-03, BR-MD-09).</summary>
    Task<IReadOnlyList<CategoryOptionDto>> GetActiveOptionsAsync(CancellationToken cancellationToken = default);
    Task<CategoryDto> CreateAsync(CategorySaveRequest request, CancellationToken cancellationToken = default);
    Task<CategoryDto> UpdateAsync(int id, CategorySaveRequest request, CancellationToken cancellationToken = default);
    Task<CategoryDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<CategoryDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default);
}

public sealed class CategoryService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IAuditWriter audit) : ICategoryService
{
    public const string EntityType = "Category";
    public const string Separator = " › ";

    public async Task<IReadOnlyList<CategoryDto>> ListAsync(bool includeInactive = true, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var query = db.Categories.AsNoTracking();
        if (!includeInactive) query = query.Where(c => c.IsActive);
        var rows = await Project(query).ToListAsync(cancellationToken);
        return Order(rows).Select(ToDto).ToList();
    }

    public async Task<CategoryDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var row = await Project(db.Categories.AsNoTracking().Where(c => c.CategoryId == id)).FirstOrNotFoundAsync(cancellationToken);
        return ToDto(row);
    }

    public async Task<IReadOnlyList<CategoryOptionDto>> GetActiveOptionsAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var rows = await db.Categories.AsNoTracking()
            .Where(c => c.IsActive && (c.ParentCategoryId == null || c.ParentCategory!.IsActive))
            .Select(c => new { c.CategoryId, c.Name, c.ParentCategoryId, ParentName = c.ParentCategory != null ? c.ParentCategory.Name : null })
            .ToListAsync(cancellationToken);
        return rows
            .OrderBy(r => r.ParentName ?? r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.ParentCategoryId is null ? 0 : 1)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new CategoryOptionDto(r.CategoryId, r.Name, r.ParentCategoryId,
                r.ParentName is null ? r.Name : r.ParentName + Separator + r.Name, r.ParentCategoryId is null ? 1 : 2))
            .ToList();
    }

    public async Task<CategoryDto> CreateAsync(CategorySaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var name = await ValidateAsync(null, request, cancellationToken);
        var category = new Category { Name = name, ParentCategoryId = request.ParentCategoryId, IsActive = true };
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            db.Categories.Add(category);
            var changes = Snapshot(category);
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, category.CategoryId.ToString(), $"Category {await PathAsync(category, ct)} created", changes);
            await db.SaveChangesAsync(ct);
            return category.CategoryId;
        }, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<CategoryDto> UpdateAsync(int id, CategorySaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var category = await db.Categories.Where(c => c.CategoryId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(category, request.RowVersion);
        var name = await ValidateAsync(category, request, cancellationToken);
        category.Name = name;
        category.ParentCategoryId = request.ParentCategoryId;
        audit.WriteUpdate(category, EntityType, id.ToString(), $"Category {await PathAsync(category, cancellationToken)} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<CategoryDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var category = await db.Categories.Include(c => c.ParentCategory).Where(c => c.CategoryId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(category, rowVersion);
        if (category.ParentCategory is { IsActive: false } parent)
            throw AppException.InactiveReference($"Category {parent.Name}", "parentCategoryId");
        if (!category.IsActive)
        {
            category.IsActive = true;
            audit.Write(AuditActions.Activate, EntityType, id.ToString(), $"Category {await PathAsync(category, cancellationToken)} activated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(false, true) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<CategoryDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var category = await db.Categories.Where(c => c.CategoryId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(category, rowVersion);
        if (category.IsActive)
        {
            var blockers = await DeactivationChecks.ForCategoryAsync(db, id, cancellationToken);
            if (blockers.Count > 0) throw MasterDataRules.DeactivationBlocked($"Category {category.Name}", blockers);
            category.IsActive = false;
            audit.Write(AuditActions.Deactivate, EntityType, id.ToString(), $"Category {await PathAsync(category, cancellationToken)} deactivated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(true, false) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        _ = await db.Categories.AsNoTracking().Where(c => c.CategoryId == id).Select(c => c.CategoryId).FirstOrNotFoundAsync(cancellationToken);
        var blockers = await DeactivationChecks.ForCategoryAsync(db, id, cancellationToken);
        return new DeactivationCheckDto(blockers.Count == 0, blockers);
    }

    /// <summary>
    /// BR-MD-04: name required (≤ 100) and unique within the parent; at most two levels (the parent must be a root and
    /// a category with sub-categories cannot move under another); the parent must exist and be active (BR-MD-09).
    /// Shared with CSV import.
    /// </summary>
    private async Task<string> ValidateAsync(Category? existing, CategorySaveRequest request, CancellationToken ct)
    {
        var v = new ValidationBuilder().Required(request.Name, "name", "Name", 100);
        v.ThrowIfAny();
        var name = request.Name!.Trim();
        if (request.ParentCategoryId is { } parentId)
        {
            if (existing is not null && parentId == existing.CategoryId)
                throw AppException.Validation("parentCategoryId", "A category can't be its own parent.");
            var parent = await db.Categories.AsNoTracking().Where(c => c.CategoryId == parentId)
                .Select(c => new { c.Name, c.ParentCategoryId, c.IsActive }).FirstOrDefaultAsync(ct)
                ?? throw AppException.Validation("parentCategoryId", "The parent category doesn't exist.");
            if (parent.ParentCategoryId is not null)
                throw AppException.Validation("parentCategoryId", "Categories have at most two levels: a sub-category can't have sub-categories.");
            if (existing is not null && await db.Categories.AnyAsync(c => c.ParentCategoryId == existing.CategoryId, ct))
                throw AppException.Validation("parentCategoryId", "Categories have at most two levels: this category has sub-categories, so it can't move under another.");
            if (!parent.IsActive && (existing is null || existing.ParentCategoryId != parentId))
                throw AppException.InactiveReference($"Category {parent.Name}", "parentCategoryId");
        }
        var duplicate = await db.Categories.AnyAsync(c => c.ParentCategoryId == request.ParentCategoryId && c.Name == name
                                                          && (existing == null || c.CategoryId != existing.CategoryId), ct);
        if (duplicate)
            throw AppException.Validation("name", request.ParentCategoryId is null
                ? $"A top-level category named \"{name}\" already exists."
                : $"This category already has a sub-category named \"{name}\".");
        return name;
    }

    private async Task<string> PathAsync(Category category, CancellationToken ct)
    {
        if (category.ParentCategoryId is not { } parentId) return category.Name;
        var parent = await db.Categories.AsNoTracking().Where(c => c.CategoryId == parentId).Select(c => c.Name).FirstOrDefaultAsync(ct);
        return parent is null ? category.Name : parent + Separator + category.Name;
    }

    private Dictionary<string, FieldChange> Snapshot(Category category)
    {
        var changes = AuditWriter.ChangesOf(db.Entry(category));
        changes.Remove(nameof(Category.CategoryId));
        return changes;
    }

    private sealed record Row(int CategoryId, string Name, int? ParentCategoryId, string? ParentName, bool IsActive,
        int ProductCount, int SubCategoryCount, byte[] RowVersion);

    private IQueryable<Row> Project(IQueryable<Category> query) => query.Select(c => new Row(
        c.CategoryId, c.Name, c.ParentCategoryId, c.ParentCategory != null ? c.ParentCategory.Name : null, c.IsActive,
        db.Products.Count(p => p.CategoryId == c.CategoryId && p.IsActive),
        db.Categories.Count(s => s.ParentCategoryId == c.CategoryId),
        c.RowVersion));

    private static IEnumerable<Row> Order(List<Row> rows)
    {
        var roots = rows.Where(r => r.ParentCategoryId is null).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var rootIds = roots.Select(r => r.CategoryId).ToHashSet();
        foreach (var root in roots)
        {
            yield return root;
            foreach (var child in rows.Where(r => r.ParentCategoryId == root.CategoryId).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
                yield return child;
        }
        // Sub-categories whose parent was filtered out (inactive parent, includeInactive=false).
        foreach (var orphan in rows.Where(r => r.ParentCategoryId is { } p && !rootIds.Contains(p)).OrderBy(r => r.Name))
            yield return orphan;
    }

    private CategoryDto ToDto(Row r) => new(
        r.CategoryId, r.Name, r.ParentCategoryId, r.ParentName,
        r.ParentName is null ? r.Name : r.ParentName + Separator + r.Name,
        r.ParentCategoryId is null ? 1 : 2, r.IsActive, r.ProductCount, r.SubCategoryCount, r.RowVersion,
        MasterDataActions.For(user, Permissions.ProductsManage, r.IsActive));
}
