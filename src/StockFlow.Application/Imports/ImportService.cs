using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Partners;
using StockFlow.Application.MasterData.Products;
using StockFlow.Application.MasterData.Warehouses;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Imports;

/// <summary>
/// CSV import (M3-09, S-41, BR-MD-10): templates, dry run (every row checked with the same rules as the forms) and
/// an all-or-nothing commit in one transaction with one audit entry per import.
/// </summary>
public interface IImportService
{
    Task<IReadOnlyList<ImportEntityInfo>> GetEntitiesAsync(CancellationToken cancellationToken = default);
    /// <summary>GET /imports/templates/{entity}: header row only.</summary>
    Task<ExportFile> GetTemplateAsync(string entity, CancellationToken cancellationToken = default);
    Task<ImportDryRunResultDto> DryRunAsync(string entity, byte[] content, CancellationToken cancellationToken = default);
    Task<ImportCommitResultDto> CommitAsync(string entity, byte[] content, CancellationToken cancellationToken = default);
    /// <summary>The dry-run errors as a downloadable CSV (Row, Column, Message).</summary>
    Task<ExportFile> GetErrorFileAsync(string entity, IReadOnlyList<ImportRowError> errors, CancellationToken cancellationToken = default);
}

public sealed class ImportService(
    IStockFlowDbContext db, IAuthorizationGuard guard, IAuditWriter audit, IBusinessClock clock, IOpeningStockImporter openingStock)
    : IImportService
{
    public const string EntityType = "Import";

    private sealed record Plan(int Rows, List<ImportRowError> Errors, Func<CancellationToken, Task<(int Created, IReadOnlyList<string> Keys)>> Commit);

    public Task<IReadOnlyList<ImportEntityInfo>> GetEntitiesAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ImportRun);
        IReadOnlyList<ImportEntityInfo> list = ImportCatalog.Entities
            .Select(e => e.Entity == ImportEntity.OpeningStock ? e with { CommitAvailable = openingStock.CommitAvailable } : e)
            .ToList();
        return Task.FromResult(list);
    }

    public Task<ExportFile> GetTemplateAsync(string entity, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ImportRun);
        var info = Resolve(entity, requireEntityPermission: false);
        return Task.FromResult(new ExportFile($"{info.Slug}-template.csv", TabularExport.CsvContentType, TabularExport.HeaderOnlyCsv(info.Columns)));
    }

    public async Task<ImportDryRunResultDto> DryRunAsync(string entity, byte[] content, CancellationToken cancellationToken = default)
    {
        var info = Resolve(entity, requireEntityPermission: true);
        var file = ImportCsvReader.Read(content, info);
        if (file.FileErrors.Count > 0)
            return new ImportDryRunResultDto(info.Slug, 0, 0, 0, file.FileErrors, false);
        var plan = await PlanAsync(info, file.Rows, cancellationToken);
        var errors = plan.Errors.OrderBy(e => e.Row).ThenBy(e => e.Column).ToList();
        var rowsWithErrors = errors.Select(e => e.Row).Distinct().Count();
        var canCommit = errors.Count == 0 && (info.Entity != ImportEntity.OpeningStock || openingStock.CommitAvailable);
        return new ImportDryRunResultDto(info.Slug, plan.Rows, plan.Rows - rowsWithErrors, rowsWithErrors, errors, canCommit);
    }

    public async Task<ImportCommitResultDto> CommitAsync(string entity, byte[] content, CancellationToken cancellationToken = default)
    {
        var info = Resolve(entity, requireEntityPermission: true);
        var file = ImportCsvReader.Read(content, info);
        var errors = file.FileErrors.ToList();
        Plan? plan = null;
        if (errors.Count == 0)
        {
            plan = await PlanAsync(info, file.Rows, cancellationToken);
            errors.AddRange(plan.Errors);
        }
        if (errors.Count > 0 || plan is null)
        {
            var rows = errors.Select(e => e.Row).Distinct().Count();
            throw new AppException(ErrorCodes.ValidationFailed,
                $"The file has errors in {rows} row{(rows == 1 ? "" : "s")}; nothing was imported. Run the check to see them.",
                errors.OrderBy(e => e.Row).Take(100)
                    .Select(e => new FieldError(ErrorCodes.ValidationFailed, e.Column, $"Row {e.Row}: {e.Message}")).ToList());
        }

        var created = await db.ExecuteInTransactionAsync(async ct =>
        {
            var (count, keys) = await plan.Commit(ct);
            audit.Write(AuditActions.Import, EntityType, info.Slug, $"Imported {count} {info.Title.ToLowerInvariant()} from CSV",
                new { entity = info.Slug, rows = plan.Rows, created = count, keys = keys.Take(200).ToList() });
            await db.SaveChangesAsync(ct);
            return count;
        }, cancellationToken);
        return new ImportCommitResultDto(info.Slug, created, info.ListUrl);
    }

    public Task<ExportFile> GetErrorFileAsync(string entity, IReadOnlyList<ImportRowError> errors, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ImportRun);
        var info = Resolve(entity, requireEntityPermission: false);
        var bytes = TabularExport.ToCsv(
        [
            new ExportColumn<ImportRowError>("Row", e => e.Row),
            new("Column", e => e.Column),
            new("Message", e => e.Message),
        ], errors);
        return Task.FromResult(new ExportFile($"{info.Slug}-errors.csv", TabularExport.CsvContentType, bytes));
    }

    private ImportEntityInfo Resolve(string entity, bool requireEntityPermission)
    {
        guard.Require(Permissions.ImportRun);
        var info = ImportCatalog.Find(entity) ?? throw AppException.NotFound("Import entity");
        if (requireEntityPermission && info.Permission != Permissions.ImportRun) guard.Require(info.Permission);
        return info;
    }

    private Task<Plan> PlanAsync(ImportEntityInfo info, IReadOnlyList<ImportCsvRow> rows, CancellationToken ct) => info.Entity switch
    {
        ImportEntity.Categories => CategoriesAsync(rows, ct),
        ImportEntity.Units => UnitsAsync(rows, ct),
        ImportEntity.Products => ProductsAsync(rows, ct),
        ImportEntity.Warehouses => WarehousesAsync(rows, ct),
        ImportEntity.Suppliers => SuppliersAsync(rows, ct),
        ImportEntity.Customers => CustomersAsync(rows, ct),
        ImportEntity.OpeningStock => OpeningStockAsync(rows, ct),
        _ => throw AppException.NotFound("Import entity"),
    };

    // ---------- categories: Name, ParentName ----------

    private async Task<Plan> CategoriesAsync(IReadOnlyList<ImportCsvRow> rows, CancellationToken ct)
    {
        var errors = new List<ImportRowError>();
        var existing = await db.Categories.AsNoTracking().Select(c => new { c.CategoryId, c.Name, c.ParentCategoryId, c.IsActive }).ToListAsync(ct);
        var roots = existing.Where(c => c.ParentCategoryId is null).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var childNames = existing.Where(c => c.ParentCategoryId is not null).Select(c => (c.ParentCategoryId!.Value, c.Name.ToUpperInvariant())).ToHashSet();
        var fileRoots = rows.Where(r => r["ParentName"] is null && r["Name"] is { Length: <= 100 }).Select(r => r["Name"]!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var accepted = new List<(string Name, string? Parent)>();

        foreach (var row in rows)
        {
            var name = row["Name"];
            var parent = row["ParentName"];
            var rowErrors = Map(row.Row, new ValidationBuilder().Required(name, "name", "Name", 100).MaxLength(parent, "parentName", "ParentName", 100), ColumnFor);
            if (rowErrors.Count > 0) { errors.AddRange(rowErrors); continue; }
            if (parent is not null)
            {
                if (roots.TryGetValue(parent, out var root))
                {
                    if (!root.IsActive) errors.Add(new(row.Row, "ParentName", $"Category {root.Name} is inactive and can't be used."));
                    else if (childNames.Contains((root.CategoryId, name!.ToUpperInvariant())))
                        errors.Add(new(row.Row, "Name", $"Category {root.Name} already has a sub-category named \"{name}\"."));
                }
                else if (!fileRoots.Contains(parent))
                {
                    errors.Add(new(row.Row, "ParentName", existing.Any(c => c.ParentCategoryId is not null && string.Equals(c.Name, parent, StringComparison.OrdinalIgnoreCase))
                        ? $"{parent} is a sub-category; categories have at most two levels."
                        : $"Parent category {parent} doesn't exist. Add it as a row without ParentName or create it first."));
                }
            }
            else if (roots.ContainsKey(name!))
            {
                errors.Add(new(row.Row, "Name", $"A top-level category named \"{name}\" already exists."));
            }
            var key = (parent ?? "") + "\u0001" + name;
            if (seen.TryGetValue(key, out var first)) errors.Add(new(row.Row, "Name", $"Duplicate of row {first}."));
            else seen[key] = row.Row;
            accepted.Add((name!, parent));
        }

        return new Plan(rows.Count, errors, async c =>
        {
            var newRoots = accepted.Where(a => a.Parent is null).Select(a => new Category { Name = a.Name, IsActive = true }).ToList();
            db.Categories.AddRange(newRoots);
            await db.SaveChangesAsync(c);
            var rootIds = existing.Where(e => e.ParentCategoryId is null).ToDictionary(e => e.Name, e => e.CategoryId, StringComparer.OrdinalIgnoreCase);
            foreach (var r in newRoots) rootIds[r.Name] = r.CategoryId;
            var children = accepted.Where(a => a.Parent is not null)
                .Select(a => new Category { Name = a.Name, ParentCategoryId = rootIds[a.Parent!], IsActive = true }).ToList();
            db.Categories.AddRange(children);
            await db.SaveChangesAsync(c);
            return (accepted.Count, accepted.Select(a => a.Parent is null ? a.Name : a.Parent + " › " + a.Name).ToList());
        });
    }

    // ---------- units: Code, Name, AllowsDecimal ----------

    private async Task<Plan> UnitsAsync(IReadOnlyList<ImportCsvRow> rows, CancellationToken ct)
    {
        var errors = new List<ImportRowError>();
        var existing = (await db.UnitsOfMeasure.AsNoTracking().Select(u => u.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var units = new List<UnitOfMeasure>();
        foreach (var row in rows)
        {
            var code = MasterDataRules.NormalizeCode(row["Code"]);
            var v = new ValidationBuilder().Required(code, "code", "Code", 10).Required(row["Name"], "name", "Name", 50);
            var rowErrors = Map(row.Row, v, ColumnFor);
            if (!ImportValueParser.TryBool(row["AllowsDecimal"], out var allowsDecimal))
                rowErrors.Add(new(row.Row, "AllowsDecimal", "AllowsDecimal must be true or false."));
            if (code.Length > 0 && existing.Contains(code)) rowErrors.Add(new(row.Row, "Code", $"Unit code {code} is already used."));
            if (code.Length > 0)
            {
                if (seen.TryGetValue(code, out var first)) rowErrors.Add(new(row.Row, "Code", $"Unit code {code} is also on row {first}."));
                else seen[code] = row.Row;
            }
            errors.AddRange(rowErrors);
            if (rowErrors.Count == 0) units.Add(new UnitOfMeasure { Code = code, Name = row["Name"]!, AllowsDecimal = allowsDecimal, IsActive = true });
        }
        return new Plan(rows.Count, errors, async c =>
        {
            db.UnitsOfMeasure.AddRange(units);
            await db.SaveChangesAsync(c);
            return (units.Count, units.Select(u => u.Code).ToList());
        });
    }

    // ---------- products ----------

    private static readonly Dictionary<string, string> ProductColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["categoryId"] = "Category",
        ["unitOfMeasureId"] = "UnitCode",
    };

    private async Task<Plan> ProductsAsync(IReadOnlyList<ImportCsvRow> rows, CancellationToken ct)
    {
        var errors = new List<ImportRowError>();
        var categories = await db.Categories.AsNoTracking().Select(c => new { c.CategoryId, c.Name, c.ParentCategoryId, c.IsActive }).ToListAsync(ct);
        var units = await db.UnitsOfMeasure.AsNoTracking().Select(u => new { u.UnitOfMeasureId, u.Code, u.IsActive, u.AllowsDecimal })
            .ToDictionaryAsync(u => u.Code, StringComparer.OrdinalIgnoreCase, ct);
        var skus = rows.Select(r => MasterDataRules.NormalizeSku(r["Sku"])).Where(s => s.Length > 0).Distinct().ToList();
        var barcodes = rows.Select(r => r["Barcode"]).Where(b => b is not null).Select(b => b!).Distinct().ToList();
        var existingSkus = (await ChunkedAsync(skus, chunk => db.Products.AsNoTracking().Where(p => chunk.Contains(p.Sku)).Select(p => p.Sku), ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingBarcodes = (await ChunkedAsync(barcodes, chunk => db.Products.AsNoTracking().Where(p => p.Barcode != null && chunk.Contains(p.Barcode)).Select(p => p.Barcode!), ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seenSku = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var seenBarcode = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var products = new List<Product>();

        foreach (var row in rows)
        {
            var rowErrors = new List<ImportRowError>();
            var sku = MasterDataRules.NormalizeSku(row["Sku"]);

            int? categoryId = null;
            var categoryName = row["Category"];
            var subName = row["SubCategory"];
            if (categoryName is null) rowErrors.Add(new(row.Row, "Category", "Category is required."));
            else
            {
                var root = categories.FirstOrDefault(c => c.ParentCategoryId is null && string.Equals(c.Name, categoryName, StringComparison.OrdinalIgnoreCase));
                if (root is null) rowErrors.Add(new(row.Row, "Category", $"Category {categoryName} doesn't exist."));
                else if (!root.IsActive) rowErrors.Add(new(row.Row, "Category", $"Category {root.Name} is inactive and can't be used."));
                else if (subName is null) categoryId = root.CategoryId;
                else
                {
                    var sub = categories.FirstOrDefault(c => c.ParentCategoryId == root.CategoryId && string.Equals(c.Name, subName, StringComparison.OrdinalIgnoreCase));
                    if (sub is null) rowErrors.Add(new(row.Row, "SubCategory", $"Category {root.Name} has no sub-category {subName}."));
                    else if (!sub.IsActive) rowErrors.Add(new(row.Row, "SubCategory", $"Category {sub.Name} is inactive and can't be used."));
                    else categoryId = sub.CategoryId;
                }
            }

            var unitCode = row["UnitCode"];
            var unit = unitCode is null ? null : units.GetValueOrDefault(unitCode);
            if (unitCode is null) rowErrors.Add(new(row.Row, "UnitCode", "UnitCode is required."));
            else if (unit is null) rowErrors.Add(new(row.Row, "UnitCode", $"Unit {unitCode} doesn't exist."));
            else if (!unit.IsActive) rowErrors.Add(new(row.Row, "UnitCode", $"Unit {unit.Code} is inactive and can't be used."));

            decimal? min = null, purchase = null, sales = null;
            if (!ImportValueParser.TryDecimal(row["MinimumStock"], out min)) rowErrors.Add(new(row.Row, "MinimumStock", "MinimumStock must be a number."));
            if (!ImportValueParser.TryDecimal(row["DefaultPurchasePrice"], out purchase)) rowErrors.Add(new(row.Row, "DefaultPurchasePrice", "DefaultPurchasePrice must be a number."));
            if (!ImportValueParser.TryDecimal(row["DefaultSalesPrice"], out sales)) rowErrors.Add(new(row.Row, "DefaultSalesPrice", "DefaultSalesPrice must be a number."));

            var request = new ProductSaveRequest
            {
                Sku = sku,
                Name = row["Name"],
                CategoryId = categoryId ?? int.MaxValue, // resolution errors are reported above
                UnitOfMeasureId = unit?.UnitOfMeasureId ?? int.MaxValue,
                Barcode = row["Barcode"],
                MinimumStock = min ?? 0m,
                DefaultPurchasePrice = purchase,
                DefaultSalesPrice = sales,
                Description = row["Description"],
            };
            rowErrors.AddRange(Map(row.Row, ProductService.ValidateFields(request, sku, unit?.AllowsDecimal), f => ProductColumns.GetValueOrDefault(f) ?? ColumnFor(f)));

            if (sku.Length > 0)
            {
                if (existingSkus.Contains(sku)) rowErrors.Add(new(row.Row, "Sku", $"SKU {sku} is already used by another product."));
                if (seenSku.TryGetValue(sku, out var first)) rowErrors.Add(new(row.Row, "Sku", $"SKU {sku} is also on row {first}."));
                else seenSku[sku] = row.Row;
            }
            if (request.Barcode is { } barcode)
            {
                if (existingBarcodes.Contains(barcode)) rowErrors.Add(new(row.Row, "Barcode", $"Barcode {barcode} is already used by another product."));
                if (seenBarcode.TryGetValue(barcode, out var first)) rowErrors.Add(new(row.Row, "Barcode", $"Barcode {barcode} is also on row {first}."));
                else seenBarcode[barcode] = row.Row;
            }

            errors.AddRange(rowErrors);
            if (rowErrors.Count == 0)
                products.Add(new Product
                {
                    Sku = sku,
                    Name = request.Name!.Trim(),
                    CategoryId = categoryId!.Value,
                    UnitOfMeasureId = unit!.UnitOfMeasureId,
                    Barcode = MasterDataRules.Clean(request.Barcode),
                    MinimumStock = request.MinimumStock,
                    DefaultPurchasePrice = purchase,
                    DefaultSalesPrice = sales,
                    Description = MasterDataRules.Clean(request.Description),
                    IsActive = true,
                });
        }
        return new Plan(rows.Count, errors, async c =>
        {
            db.Products.AddRange(products);
            await db.SaveChangesAsync(c);
            return (products.Count, products.Select(p => p.Sku).ToList());
        });
    }

    // ---------- warehouses ----------

    private async Task<Plan> WarehousesAsync(IReadOnlyList<ImportCsvRow> rows, CancellationToken ct)
    {
        var existing = (await db.Warehouses.AsNoTracking().Select(w => w.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var errors = new List<ImportRowError>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var warehouses = new List<Warehouse>();
        foreach (var row in rows)
        {
            var code = MasterDataRules.NormalizeCode(row["Code"]);
            var r = new WarehouseSaveRequest
            {
                Code = code, Name = row["Name"], AddressLine1 = row["AddressLine1"], AddressLine2 = row["AddressLine2"], City = row["City"],
                Region = row["Region"], PostalCode = row["PostalCode"], Country = row["Country"], ContactPerson = row["ContactPerson"],
                Phone = row["Phone"], Email = row["Email"],
            };
            var rowErrors = Map(row.Row, WarehouseService.ValidateFields(r, code), ColumnFor);
            CheckCode(row.Row, code, existing, seen, rowErrors, "Warehouse");
            errors.AddRange(rowErrors);
            if (rowErrors.Count == 0)
                warehouses.Add(new Warehouse
                {
                    Code = code, Name = r.Name!, AddressLine1 = r.AddressLine1!, AddressLine2 = r.AddressLine2, City = r.City!, Region = r.Region,
                    PostalCode = r.PostalCode, Country = r.Country!, ContactPerson = r.ContactPerson, Phone = r.Phone, Email = r.Email, IsActive = true,
                });
        }
        return new Plan(rows.Count, errors, async c =>
        {
            db.Warehouses.AddRange(warehouses);
            await db.SaveChangesAsync(c);
            return (warehouses.Count, warehouses.Select(w => w.Code).ToList());
        });
    }

    // ---------- suppliers ----------

    private async Task<Plan> SuppliersAsync(IReadOnlyList<ImportCsvRow> rows, CancellationToken ct)
    {
        var existing = (await db.Suppliers.AsNoTracking().Select(s => s.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var errors = new List<ImportRowError>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var suppliers = new List<Supplier>();
        foreach (var row in rows)
        {
            var code = MasterDataRules.NormalizeCode(row["Code"]);
            var r = new SupplierSaveRequest
            {
                Code = code, Name = row["Name"], ContactPerson = row["ContactPerson"], Phone = row["Phone"], Email = row["Email"],
                AddressLine1 = row["AddressLine1"], AddressLine2 = row["AddressLine2"], City = row["City"], Region = row["Region"],
                PostalCode = row["PostalCode"], Country = row["Country"], TaxIdentifier = row["TaxIdentifier"],
            };
            var rowErrors = Map(row.Row, SupplierService.ValidateFields(r, code), ColumnFor);
            CheckCode(row.Row, code, existing, seen, rowErrors, "Supplier");
            errors.AddRange(rowErrors);
            if (rowErrors.Count == 0)
                suppliers.Add(new Supplier
                {
                    Code = code, Name = r.Name!, ContactPerson = r.ContactPerson, Phone = r.Phone, Email = r.Email, AddressLine1 = r.AddressLine1,
                    AddressLine2 = r.AddressLine2, City = r.City, Region = r.Region, PostalCode = r.PostalCode, Country = r.Country,
                    TaxIdentifier = r.TaxIdentifier, IsActive = true,
                });
        }
        return new Plan(rows.Count, errors, async c =>
        {
            db.Suppliers.AddRange(suppliers);
            await db.SaveChangesAsync(c);
            return (suppliers.Count, suppliers.Select(s => s.Code).ToList());
        });
    }

    // ---------- customers ----------

    private async Task<Plan> CustomersAsync(IReadOnlyList<ImportCsvRow> rows, CancellationToken ct)
    {
        var existing = (await db.Customers.AsNoTracking().Select(c => c.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var errors = new List<ImportRowError>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var customers = new List<Customer>();
        foreach (var row in rows)
        {
            var code = MasterDataRules.NormalizeCode(row["Code"]);
            var r = new CustomerSaveRequest
            {
                Code = code, Name = row["Name"], ContactPerson = row["ContactPerson"], Phone = row["Phone"], Email = row["Email"],
                BillingAddressLine1 = row["BillingAddressLine1"], BillingAddressLine2 = row["BillingAddressLine2"], BillingCity = row["BillingCity"],
                BillingRegion = row["BillingRegion"], BillingPostalCode = row["BillingPostalCode"], BillingCountry = row["BillingCountry"],
                ShippingAddressLine1 = row["ShippingAddressLine1"], ShippingAddressLine2 = row["ShippingAddressLine2"], ShippingCity = row["ShippingCity"],
                ShippingRegion = row["ShippingRegion"], ShippingPostalCode = row["ShippingPostalCode"], ShippingCountry = row["ShippingCountry"],
            };
            var rowErrors = Map(row.Row, CustomerService.ValidateFields(r, code), ColumnFor);
            CheckCode(row.Row, code, existing, seen, rowErrors, "Customer");
            errors.AddRange(rowErrors);
            if (rowErrors.Count == 0)
                customers.Add(new Customer
                {
                    Code = code, Name = r.Name!, ContactPerson = r.ContactPerson, Phone = r.Phone, Email = r.Email,
                    BillingAddressLine1 = r.BillingAddressLine1, BillingAddressLine2 = r.BillingAddressLine2, BillingCity = r.BillingCity,
                    BillingRegion = r.BillingRegion, BillingPostalCode = r.BillingPostalCode, BillingCountry = r.BillingCountry,
                    ShippingAddressLine1 = r.ShippingAddressLine1, ShippingAddressLine2 = r.ShippingAddressLine2, ShippingCity = r.ShippingCity,
                    ShippingRegion = r.ShippingRegion, ShippingPostalCode = r.ShippingPostalCode, ShippingCountry = r.ShippingCountry, IsActive = true,
                });
        }
        return new Plan(rows.Count, errors, async c =>
        {
            db.Customers.AddRange(customers);
            await db.SaveChangesAsync(c);
            return (customers.Count, customers.Select(x => x.Code).ToList());
        });
    }

    // ---------- opening stock (validation here, posting by the adjustments module) ----------

    private async Task<Plan> OpeningStockAsync(IReadOnlyList<ImportCsvRow> rows, CancellationToken ct)
    {
        var input = rows.Select(r => new OpeningStockImportRow(r.Row, r["Sku"], r["WarehouseCode"], r["Quantity"], r["UnitCost"])).ToList();
        var errors = (await openingStock.ValidateAsync(input, ct)).ToList();
        return new Plan(rows.Count, errors, async c =>
        {
            var count = await openingStock.CommitAsync(input, c);
            return (count, input.Select(i => $"{i.Sku}@{i.WarehouseCode}").ToList());
        });
    }

    // ---------- helpers ----------

    private static void CheckCode(int row, string code, HashSet<string> existing, Dictionary<string, int> seen, List<ImportRowError> errors, string label)
    {
        if (code.Length == 0) return;
        if (existing.Contains(code)) errors.Add(new(row, "Code", $"{label} code {code} is already used."));
        if (seen.TryGetValue(code, out var first)) errors.Add(new(row, "Code", $"{label} code {code} is also on row {first}."));
        else seen[code] = row;
    }

    /// <summary>Field paths of the form rules ("addressLine1") → template columns ("AddressLine1").</summary>
    private static string ColumnFor(string field) => field.Length == 0 ? field : char.ToUpperInvariant(field[0]) + field[1..];

    private static List<ImportRowError> Map(int row, ValidationBuilder builder, Func<string, string> column) =>
        ImportValueParser.Errors(builder).Select(e => new ImportRowError(row, e.Field is null ? null : column(e.Field), e.Detail)).ToList();

    /// <summary>Runs an IN (...) query in chunks to stay below SQL Server's parameter limits.</summary>
    private static async Task<List<string>> ChunkedAsync(List<string> values, Func<List<string>, IQueryable<string>> query, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var chunk in values.Chunk(1000))
            result.AddRange(await query(chunk.ToList()).ToListAsync(ct));
        return result;
    }
}
