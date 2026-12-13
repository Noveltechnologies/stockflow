using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData.Categories;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;

namespace StockFlow.Application.MasterData.Products;

public interface IProductService
{
    Task<PagedResult<ProductListItemDto>> ListAsync(ProductFilter filter, PageRequest page, CancellationToken cancellationToken = default);
    Task<ProductDto> GetAsync(int id, CancellationToken cancellationToken = default);
    Task<ProductDto> CreateAsync(ProductSaveRequest request, CancellationToken cancellationToken = default);
    Task<ProductDto> UpdateAsync(int id, ProductSaveRequest request, CancellationToken cancellationToken = default);
    Task<ProductDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<ProductDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>GET /products/{id}/stock: per warehouse in the user's scope (Inventory.View).</summary>
    Task<IReadOnlyList<ProductStockRowDto>> GetStockAsync(int id, CancellationToken cancellationToken = default);
    Task<PagedResult<StockMovementDto>> GetMovementsAsync(int id, PageRequest page, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OpenOrderLineDto>> GetOpenOrdersAsync(int id, CancellationToken cancellationToken = default);
    Task<ExportFile> ExportAsync(ProductFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default);
}

public sealed class ProductService(
    IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IAuditWriter audit, IBusinessClock clock,
    IProductInventoryQueryService inventory) : IProductService
{
    public const string EntityType = "Product";

    public async Task<PagedResult<ProductListItemDto>> ListAsync(ProductFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await Query(filter, page.SearchTerm).ToPagedResultAsync(page, "sku", cancellationToken);
    }

    public async Task<ProductDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var showStock = user.HasPermission(Permissions.InventoryView);
        var balances = db.InventoryBalances.AsNoTracking().InScope(user, b => b.WarehouseId);
        var dto = await db.Products.AsNoTracking().Where(p => p.ProductId == id).Select(p => new ProductDto
        {
            ProductId = p.ProductId,
            Sku = p.Sku,
            Name = p.Name,
            Description = p.Description,
            CategoryId = p.CategoryId,
            ParentCategoryId = p.Category!.ParentCategoryId,
            CategoryPath = p.Category.ParentCategory != null ? p.Category.ParentCategory.Name + CategoryService.Separator + p.Category.Name : p.Category.Name,
            UnitOfMeasureId = p.UnitOfMeasureId,
            UnitCode = p.UnitOfMeasure!.Code,
            AllowsDecimal = p.UnitOfMeasure.AllowsDecimal,
            Barcode = p.Barcode,
            MinimumStock = p.MinimumStock,
            DefaultPurchasePrice = p.DefaultPurchasePrice,
            DefaultSalesPrice = p.DefaultSalesPrice,
            AverageCost = p.AverageCost,
            HasTransactions = p.HasTransactions,
            IsActive = p.IsActive,
            TotalOnHand = showStock ? balances.Where(b => b.ProductId == p.ProductId).Sum(b => (decimal?)b.QuantityOnHand) ?? 0m : null,
            CreatedAt = p.CreatedAt,
            ModifiedAt = p.ModifiedAt,
            RowVersion = p.RowVersion,
        }).FirstOrNotFoundAsync(cancellationToken);
        return dto with
        {
            StockValue = dto.TotalOnHand is { } onHand ? decimal.Round(onHand * dto.AverageCost, 2, MidpointRounding.AwayFromZero) : null,
            AllowedActions = MasterDataActions.For(user, Permissions.ProductsManage, dto.IsActive),
        };
    }

    public async Task<ProductDto> CreateAsync(ProductSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var sku = MasterDataRules.NormalizeSku(request.Sku);
        var allowsDecimal = await UnitAllowsDecimalAsync(request.UnitOfMeasureId, cancellationToken);
        ValidateFields(request, sku, allowsDecimal).ThrowIfAny();
        await ValidateReferencesAsync(null, request, sku, cancellationToken);

        var product = new Product { IsActive = true };
        Apply(product, request, sku);
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            db.Products.Add(product);
            var changes = AuditWriter.ChangesOf(db.Entry(product));
            changes.Remove(nameof(Product.ProductId));
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, product.ProductId.ToString(), $"Product {product.Sku} created", changes);
            await db.SaveChangesAsync(ct);
            return product.ProductId;
        }, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<ProductDto> UpdateAsync(int id, ProductSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var product = await db.Products.Where(p => p.ProductId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(product, request.RowVersion);
        var sku = MasterDataRules.NormalizeSku(request.Sku);
        var allowsDecimal = await UnitAllowsDecimalAsync(request.UnitOfMeasureId, cancellationToken);
        var v = ValidateFields(request, sku, allowsDecimal);
        if (product.HasTransactions)
        {
            v.When(sku != product.Sku, "sku", "SKU can't change after the product's first transaction.");
            v.When(request.UnitOfMeasureId != product.UnitOfMeasureId, "unitOfMeasureId", "Unit can't change after the product's first transaction.");
        }
        v.ThrowIfAny();
        await ValidateReferencesAsync(product, request, sku, cancellationToken);
        Apply(product, request, sku);
        audit.WriteUpdate(product, EntityType, id.ToString(), $"Product {product.Sku} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<ProductDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var product = await db.Products.Include(p => p.Category).ThenInclude(c => c!.ParentCategory).Include(p => p.UnitOfMeasure)
            .Where(p => p.ProductId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(product, rowVersion);
        if (!product.IsActive)
        {
            if (product.Category is { IsActive: false } || product.Category?.ParentCategory is { IsActive: false })
                throw AppException.InactiveReference($"Category {product.Category!.Name}", "categoryId");
            if (product.UnitOfMeasure is { IsActive: false })
                throw AppException.InactiveReference($"Unit {product.UnitOfMeasure.Code}", "unitOfMeasureId");
            product.IsActive = true;
            audit.Write(AuditActions.Activate, EntityType, id.ToString(), $"Product {product.Sku} activated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(false, true) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<ProductDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var product = await db.Products.Where(p => p.ProductId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(product, rowVersion);
        if (product.IsActive)
        {
            var blockers = await DeactivationChecks.ForProductAsync(db, id, cancellationToken);
            if (blockers.Count > 0) throw MasterDataRules.DeactivationBlocked($"Product {product.Sku}", blockers);
            product.IsActive = false;
            audit.Write(AuditActions.Deactivate, EntityType, id.ToString(), $"Product {product.Sku} deactivated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(true, false) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        _ = await db.Products.AsNoTracking().Where(p => p.ProductId == id).Select(p => p.ProductId).FirstOrNotFoundAsync(cancellationToken);
        var blockers = await DeactivationChecks.ForProductAsync(db, id, cancellationToken);
        return new DeactivationCheckDto(blockers.Count == 0, blockers);
    }

    public Task<IReadOnlyList<ProductStockRowDto>> GetStockAsync(int id, CancellationToken cancellationToken = default) =>
        inventory.GetProductStockAsync(id, cancellationToken);

    public Task<PagedResult<StockMovementDto>> GetMovementsAsync(int id, PageRequest page, CancellationToken cancellationToken = default) =>
        inventory.GetProductMovementsAsync(id, page, cancellationToken);

    public Task<IReadOnlyList<OpenOrderLineDto>> GetOpenOrdersAsync(int id, CancellationToken cancellationToken = default) =>
        inventory.GetProductOpenOrdersAsync(id, cancellationToken);

    public async Task<ExportFile> ExportAsync(ProductFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        guard.Require(Permissions.ReportsExport);
        var rows = await Query(filter, MasterDataRules.Clean(search)).OrderBy(p => p.Sku).Take(TabularExport.MaxRows).ToListAsync(cancellationToken);
        var showStock = user.HasPermission(Permissions.InventoryView);
        var columns = new List<ExportColumn<ProductListItemDto>>
        {
            new("SKU", p => p.Sku),
            new("Name", p => p.Name),
            new("Category", p => p.CategoryPath),
            new("Unit", p => p.UnitCode),
            new("Barcode", p => p.Barcode),
            new("MinimumStock", p => p.MinimumStock, ExportValueKind.Quantity),
        };
        if (showStock)
        {
            columns.Add(new("OnHand", p => p.TotalOnHand, ExportValueKind.Quantity));
            columns.Add(new("Available", p => p.TotalAvailable, ExportValueKind.Quantity));
            columns.Add(new("Low", p => p.IsLow, ExportValueKind.Boolean));
        }
        columns.Add(new("Status", p => p.Status));
        return TabularExport.Build("products", format, columns, rows, clock.UtcNow, "Products");
    }

    /// <summary>
    /// Format rules of the product form (BR-MD-01, BR-MD-03): SKU pattern, name ≤ 200, category and unit chosen,
    /// barcode ≤ 50, minimum stock ≥ 0 (whole number when the unit has no decimals), prices ≥ 0 with ≤ 4 decimals,
    /// description ≤ 2000. Used by the API, the form and the CSV import.
    /// </summary>
    internal static ValidationBuilder ValidateFields(ProductSaveRequest r, string sku, bool? allowsDecimal)
    {
        var v = new ValidationBuilder();
        if (sku.Length == 0) v.Add("sku", "SKU is required.");
        else if (sku.Length > MasterDataRules.SkuMaxLength) v.Add("sku", "SKU can be at most 50 characters.");
        else if (!MasterDataRules.IsValidSku(sku)) v.Add("sku", "SKU can contain only letters A–Z, digits 0–9, hyphen, underscore and dot.");
        v.Required(r.Name, "name", "Name", 200);
        v.When(r.CategoryId <= 0, "categoryId", "Category is required.");
        v.When(r.UnitOfMeasureId <= 0, "unitOfMeasureId", "Unit is required.");
        v.MaxLength(r.Barcode, "barcode", "Barcode", 50);
        v.NonNegativeDecimal(r.MinimumStock, "minimumStock", "Minimum stock", allowsDecimal ?? true);
        if (r.DefaultPurchasePrice is { } pp) v.Price(pp, "defaultPurchasePrice", "Default purchase price");
        if (r.DefaultSalesPrice is { } sp) v.Price(sp, "defaultSalesPrice", "Default sales price");
        v.MaxLength(r.Description, "description", "Description", 2000);
        return v;
    }

    private async Task<bool?> UnitAllowsDecimalAsync(int unitId, CancellationToken ct) =>
        unitId <= 0 ? null : await db.UnitsOfMeasure.AsNoTracking().Where(u => u.UnitOfMeasureId == unitId).Select(u => (bool?)u.AllowsDecimal).FirstOrDefaultAsync(ct);

    /// <summary>Category and unit exist and are active when chosen (BR-MD-03, BR-MD-09); SKU and barcode unique (BR-MD-01, BR-MD-02).</summary>
    private async Task ValidateReferencesAsync(Product? existing, ProductSaveRequest r, string sku, CancellationToken ct)
    {
        var category = await db.Categories.AsNoTracking().Where(c => c.CategoryId == r.CategoryId)
            .Select(c => new { c.Name, c.IsActive, ParentActive = c.ParentCategory == null || c.ParentCategory.IsActive }).FirstOrDefaultAsync(ct)
            ?? throw AppException.Validation("categoryId", "The category doesn't exist.");
        var unit = await db.UnitsOfMeasure.AsNoTracking().Where(u => u.UnitOfMeasureId == r.UnitOfMeasureId)
            .Select(u => new { u.Code, u.IsActive }).FirstOrDefaultAsync(ct)
            ?? throw AppException.Validation("unitOfMeasureId", "The unit doesn't exist.");

        var errors = new ValidationBuilder();
        if (await db.Products.AnyAsync(p => p.Sku == sku && (existing == null || p.ProductId != existing.ProductId), ct))
            errors.Add("sku", $"SKU {sku} is already used by another product.");
        var barcode = MasterDataRules.Clean(r.Barcode);
        if (barcode is not null && await db.Products.AnyAsync(p => p.Barcode == barcode && (existing == null || p.ProductId != existing.ProductId), ct))
            errors.Add("barcode", $"Barcode {barcode} is already used by another product.");
        errors.ThrowIfAny();

        var categoryChanged = existing is null || existing.CategoryId != r.CategoryId;
        if (categoryChanged && (!category.IsActive || !category.ParentActive))
            throw AppException.InactiveReference($"Category {category.Name}", "categoryId");
        var unitChanged = existing is null || existing.UnitOfMeasureId != r.UnitOfMeasureId;
        if (unitChanged && !unit.IsActive)
            throw AppException.InactiveReference($"Unit {unit.Code}", "unitOfMeasureId");
    }

    private static void Apply(Product p, ProductSaveRequest r, string sku)
    {
        p.Sku = sku;
        p.Name = r.Name!.Trim();
        p.CategoryId = r.CategoryId;
        p.UnitOfMeasureId = r.UnitOfMeasureId;
        p.Barcode = MasterDataRules.Clean(r.Barcode);
        p.MinimumStock = r.MinimumStock;
        p.DefaultPurchasePrice = r.DefaultPurchasePrice;
        p.DefaultSalesPrice = r.DefaultSalesPrice;
        p.Description = MasterDataRules.Clean(r.Description);
    }

    private IQueryable<ProductListItemDto> Query(ProductFilter filter, string? search)
    {
        var q = db.Products.AsNoTracking();
        q = filter.Status switch
        {
            ActiveFilter.Active => q.Where(p => p.IsActive),
            ActiveFilter.Inactive => q.Where(p => !p.IsActive),
            _ => q,
        };
        if (filter.CategoryId is { } categoryId)
            q = q.Where(p => p.CategoryId == categoryId || p.Category!.ParentCategoryId == categoryId);
        if (search is not null)
            q = q.Where(p => p.Sku.Contains(search) || p.Name.Contains(search) || (p.Barcode != null && p.Barcode.Contains(search)));

        var showStock = user.HasPermission(Permissions.InventoryView);
        var balances = db.InventoryBalances.AsNoTracking().InScope(user, b => b.WarehouseId);
        var rows = q.Select(p => new ProductListItemDto
        {
            ProductId = p.ProductId,
            Sku = p.Sku,
            Name = p.Name,
            Barcode = p.Barcode,
            CategoryId = p.CategoryId,
            CategoryPath = p.Category!.ParentCategory != null ? p.Category.ParentCategory.Name + CategoryService.Separator + p.Category.Name : p.Category.Name,
            UnitCode = p.UnitOfMeasure!.Code,
            MinimumStock = p.MinimumStock,
            TotalOnHand = showStock ? balances.Where(b => b.ProductId == p.ProductId).Sum(b => (decimal?)b.QuantityOnHand) ?? 0m : null,
            TotalAvailable = showStock ? balances.Where(b => b.ProductId == p.ProductId).Sum(b => (decimal?)(b.QuantityOnHand - b.QuantityReserved)) ?? 0m : null,
            IsLow = showStock && p.MinimumStock > 0
                    && balances.Any(b => b.ProductId == p.ProductId && b.QuantityOnHand - b.QuantityReserved < p.MinimumStock),
            AverageCost = p.AverageCost,
            IsActive = p.IsActive,
        });
        if (filter.LowStockOnly) rows = rows.Where(r => r.IsLow);
        return rows;
    }
}
