using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Imports;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Categories;
using StockFlow.Application.MasterData.Partners;
using StockFlow.Application.MasterData.Products;
using StockFlow.Application.MasterData.Units;
using StockFlow.Application.MasterData.Warehouses;
using StockFlow.Application.Search;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.IntegrationTests.Infrastructure;
using static StockFlow.IntegrationTests.MasterData.MasterDataArrange;

namespace StockFlow.IntegrationTests.MasterData;

[Collection(WebCollection.Name)]
public class MasterDataServiceTests(StockFlowWebFactory factory)
{
    private async Task<T> AsAsync<T>(string user, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = await factory.ScopeForAsync(user);
        return await action(scope.ServiceProvider);
    }

    private static T Svc<T>(IServiceProvider sp) where T : notnull => sp.GetRequiredService<T>();

    [Fact]
    public async Task BR_MD_01_sku_is_upper_cased_and_unique_case_insensitively()
    {
        var sku = Unique("abc-");
        var product = await factory.CreateProductAsync(sku.ToLowerInvariant());
        Assert.Equal(sku, product.Sku);

        var ex = await Assert.ThrowsAsync<AppException>(() => factory.CreateProductAsync(sku.ToLowerInvariant()));
        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        Assert.Contains(ex.Errors, e => e.Field == "sku");
    }

    [Fact]
    public async Task BR_MD_02_sku_and_unit_are_locked_after_the_first_transaction()
    {
        var product = await factory.CreateProductAsync();
        await factory.AddStockAsync(product.ProductId, await factory.WarehouseIdAsync("MAIN"), 3);

        var ex = await Assert.ThrowsAsync<AppException>(() => AsAsync(Users.Inventory, async sp =>
        {
            var p = await Svc<IProductService>(sp).GetAsync(product.ProductId);
            Assert.True(p.HasTransactions);
            return await Svc<IProductService>(sp).UpdateAsync(p.ProductId, new ProductSaveRequest
            {
                Sku = p.Sku + "X", Name = p.Name, CategoryId = p.CategoryId, UnitOfMeasureId = p.UnitOfMeasureId, RowVersion = p.RowVersion,
            });
        }));
        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        Assert.Contains(ex.Errors, e => e.Field == "sku");

        // Renaming is still allowed.
        var renamed = await AsAsync(Users.Inventory, async sp =>
        {
            var p = await Svc<IProductService>(sp).GetAsync(product.ProductId);
            return await Svc<IProductService>(sp).UpdateAsync(p.ProductId, new ProductSaveRequest
            {
                Sku = p.Sku, Name = "Renamed", CategoryId = p.CategoryId, UnitOfMeasureId = p.UnitOfMeasureId, MinimumStock = p.MinimumStock, RowVersion = p.RowVersion,
            });
        });
        Assert.Equal("Renamed", renamed.Name);
    }

    [Fact]
    public async Task BR_MD_04_categories_have_at_most_two_levels_and_unique_names_per_parent()
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var categories = Svc<ICategoryService>(scope.ServiceProvider);
        var root = await categories.CreateAsync(new CategorySaveRequest(Unique("Root "), null));
        var child = await categories.CreateAsync(new CategorySaveRequest("Bolts", root.CategoryId));
        Assert.Equal($"{root.Name}{CategoryService.Separator}Bolts", child.Path);

        var third = await Assert.ThrowsAsync<AppException>(() => categories.CreateAsync(new CategorySaveRequest("Too deep", child.CategoryId)));
        Assert.Equal(ErrorCodes.ValidationFailed, third.Code);

        var duplicate = await Assert.ThrowsAsync<AppException>(() => categories.CreateAsync(new CategorySaveRequest("bolts", root.CategoryId)));
        Assert.Contains(duplicate.Errors, e => e.Field == "name");
    }

    [Fact]
    public async Task M3_10_product_deactivation_is_blocked_by_stock_and_open_orders_and_lists_them()
    {
        var product = await factory.CreateProductAsync();
        var main = await factory.WarehouseIdAsync("MAIN");
        await factory.AddStockAsync(product.ProductId, main, 4);
        var (po, _) = await factory.AddOpenPurchaseOrderAsync(product.ProductId, main);

        var check = await AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).CheckDeactivationAsync(product.ProductId));
        Assert.False(check.CanDeactivate);
        Assert.Contains(check.Blockers, b => b.Kind == "stock");
        Assert.Contains(check.Blockers, b => b.Reference == po);

        var ex = await Assert.ThrowsAsync<AppException>(() => AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).DeactivateAsync(product.ProductId, product.RowVersion)));
        Assert.Equal(ErrorCodes.InvalidTransition, ex.Code);
        var details = Assert.IsType<DeactivationBlockedDetails>(ex.Details);
        Assert.Equal(check.Blockers.Count, details.Blockers.Count);
    }

    [Fact]
    public async Task BR_MD_06_product_without_stock_or_open_documents_can_be_deactivated_and_reactivated()
    {
        var product = await factory.CreateProductAsync();

        var inactive = await AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).DeactivateAsync(product.ProductId, product.RowVersion));
        Assert.False(inactive.IsActive);
        Assert.Contains(MasterDataActions.Activate, inactive.AllowedActions);

        var active = await AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).ActivateAsync(product.ProductId, inactive.RowVersion));
        Assert.True(active.IsActive);
    }

    [Fact]
    public async Task BR_MD_07_warehouse_deactivation_is_blocked_while_it_holds_stock()
    {
        // Uses a seeded warehouse: other tests in the collection expect exactly MAIN, NORTH and SOUTH to exist.
        var product = await factory.CreateProductAsync();
        var north = await factory.WarehouseIdAsync("NORTH");
        await factory.AddStockAsync(product.ProductId, north, 1);
        var warehouse = await AsAsync(Users.Admin, sp => Svc<IWarehouseService>(sp).GetAsync(north));

        var ex = await Assert.ThrowsAsync<AppException>(() => AsAsync(Users.Admin, sp => Svc<IWarehouseService>(sp).DeactivateAsync(north, warehouse.RowVersion)));
        Assert.Equal(ErrorCodes.InvalidTransition, ex.Code);
        Assert.Contains(((DeactivationBlockedDetails)ex.Details!).Blockers, b => b.Reference == product.Sku);
    }

    [Fact]
    public async Task Warehouse_code_must_be_2_to_20_characters_and_address_is_required()
    {
        var ex = await Assert.ThrowsAsync<AppException>(() => AsAsync(Users.Admin, sp => Svc<IWarehouseService>(sp).CreateAsync(new WarehouseSaveRequest { Code = "x", Name = "W" })));

        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        Assert.Contains(ex.Errors, e => e.Field == "code");
        Assert.Contains(ex.Errors, e => e.Field == "addressLine1");
        Assert.Contains(ex.Errors, e => e.Field == "city");
    }

    [Fact]
    public async Task BR_MD_08_supplier_deactivation_is_blocked_by_open_purchase_orders()
    {
        var product = await factory.CreateProductAsync();
        var (po, supplierId) = await factory.AddOpenPurchaseOrderAsync(product.ProductId, await factory.WarehouseIdAsync("MAIN"));

        var check = await AsAsync(Users.Admin, sp => Svc<ISupplierService>(sp).CheckDeactivationAsync(supplierId));

        Assert.False(check.CanDeactivate);
        Assert.Contains(check.Blockers, b => b.Reference == po);
    }

    [Fact]
    public async Task Unit_decimals_cannot_be_turned_off_once_its_products_have_transactions()
    {
        var product = await factory.CreateProductAsync(allowsDecimal: true);
        await factory.AddStockAsync(product.ProductId, await factory.WarehouseIdAsync("MAIN"), 1.5m);

        var ex = await Assert.ThrowsAsync<AppException>(() => AsAsync(Users.Inventory, async sp =>
        {
            var unit = await Svc<IUnitOfMeasureService>(sp).GetAsync(product.UnitOfMeasureId);
            return await Svc<IUnitOfMeasureService>(sp).UpdateAsync(unit.UnitOfMeasureId, new UnitOfMeasureSaveRequest(unit.Code, unit.Name, false, unit.RowVersion));
        }));
        Assert.Contains(ex.Errors, e => e.Field == "allowsDecimal");
    }

    [Fact]
    public async Task Product_update_writes_audit_with_before_and_after_values()
    {
        var product = await factory.CreateProductAsync();

        await AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).UpdateAsync(product.ProductId, new ProductSaveRequest
        {
            Sku = product.Sku, Name = "After name", CategoryId = product.CategoryId, UnitOfMeasureId = product.UnitOfMeasureId, MinimumStock = 9, RowVersion = product.RowVersion,
        }));

        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var log = await factory.Db(scope).AuditLogs.Where(a => a.EntityType == "Product" && a.EntityId == product.ProductId.ToString() && a.Action == AuditActions.Update)
            .SingleAsync();
        Assert.Contains("Test product", log.ChangesJson);
        Assert.Contains("After name", log.ChangesJson);
        Assert.Equal(Users.Inventory, log.UserName, ignoreCase: true);
    }

    [Fact]
    public async Task Stale_row_version_is_a_version_conflict()
    {
        var product = await factory.CreateProductAsync();
        var request = new ProductSaveRequest
        {
            Sku = product.Sku, Name = "First", CategoryId = product.CategoryId, UnitOfMeasureId = product.UnitOfMeasureId, RowVersion = product.RowVersion,
        };
        await AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).UpdateAsync(product.ProductId, request));

        var ex = await Record.ExceptionAsync(() => AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).UpdateAsync(product.ProductId, request with { Name = "Second" })));

        Assert.True(ex is DbUpdateConcurrencyException || ex is AppException { Code: ErrorCodes.VersionConflict }, ex?.GetType().Name);
    }

    [Fact]
    public async Task Product_stock_is_limited_to_the_users_warehouses()
    {
        var product = await factory.CreateProductAsync();
        await factory.AddStockAsync(product.ProductId, await factory.WarehouseIdAsync("MAIN"), 7);
        await factory.AddStockAsync(product.ProductId, await factory.WarehouseIdAsync("NORTH"), 2);

        var forInventory = await AsAsync(Users.Inventory, sp => Svc<IProductService>(sp).GetStockAsync(product.ProductId));
        var forWarehouse2 = await AsAsync(Users.Warehouse2, sp => Svc<IProductService>(sp).GetStockAsync(product.ProductId));

        Assert.Equal(9m, forInventory.Sum(r => r.OnHand));
        var north = Assert.Single(forWarehouse2);
        Assert.Equal(2m, north.OnHand);
    }

    [Fact]
    public async Task Customer_shipping_same_as_billing_copies_the_billing_address()
    {
        var customer = await AsAsync(Users.Admin, sp => Svc<ICustomerService>(sp).CreateAsync(new CustomerSaveRequest
        {
            Code = Unique("cus"), Name = "Shop", BillingAddressLine1 = "Main St 1", BillingCity = "Utrecht", BillingCountry = "NL", ShippingSameAsBilling = true,
            ShippingCity = "Ignored",
        }));

        Assert.Equal("Utrecht", customer.ShippingCity);
        Assert.True(customer.ShippingSameAsBilling);
    }

    [Fact]
    public async Task Search_returns_products_and_only_purchase_orders_in_the_users_scope()
    {
        var product = await factory.CreateProductAsync();
        var (mainPo, supplierId) = await factory.AddOpenPurchaseOrderAsync(product.ProductId, await factory.WarehouseIdAsync("MAIN"));
        var (southPo, _) = await factory.AddOpenPurchaseOrderAsync(product.ProductId, await factory.WarehouseIdAsync("SOUTH"), supplierId);

        var purchasing = await AsAsync(Users.Purchasing, sp => Svc<ISearchService>(sp).SearchAsync("PO-TEST-"));
        var productHits = await AsAsync(Users.Viewer, sp => Svc<ISearchService>(sp).SearchAsync(product.Sku));
        var sales = await AsAsync(Users.Sales, sp => Svc<ISearchService>(sp).SearchAsync(mainPo));

        Assert.DoesNotContain(purchasing, r => r.Title.Contains(southPo));
        Assert.Contains(await AsAsync(Users.Purchasing, sp => Svc<ISearchService>(sp).SearchAsync(mainPo)), r => r.Title.Contains(mainPo));
        Assert.Contains(productHits, r => r.Kind == SearchResultKind.Product && r.Url == $"/products/{product.ProductId}");
        Assert.DoesNotContain(sales, r => r.Kind == SearchResultKind.Document);
        Assert.Empty(await AsAsync(Users.Viewer, sp => Svc<ISearchService>(sp).SearchAsync("a")));
    }

    [Fact]
    public async Task BR_MD_10_import_dry_run_reports_row_errors_and_a_failing_commit_saves_nothing()
    {
        var good = Unique("IMP")[..9];
        var csv = Encoding.UTF8.GetBytes($"Code,Name,AllowsDecimal\n{good},Good unit,yes\n{good},Duplicate in file,no\n,Missing code,no\nBAD2,Bad flag,maybe\n");

        var dry = await AsAsync(Users.Inventory, sp => Svc<IImportService>(sp).DryRunAsync("units", csv));
        Assert.Equal(4, dry.TotalRows);
        Assert.False(dry.CanCommit);
        Assert.Contains(dry.Errors, e => e.Row == 3);
        Assert.Contains(dry.Errors, e => e.Row == 4 && e.Column == "Code");
        Assert.Contains(dry.Errors, e => e.Row == 5 && e.Column == "AllowsDecimal");

        var ex = await Assert.ThrowsAsync<AppException>(() => AsAsync(Users.Inventory, sp => Svc<IImportService>(sp).CommitAsync("units", csv)));
        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        await using (var scope = await factory.ScopeForAsync(Users.Admin))
            Assert.False(await factory.Db(scope).UnitsOfMeasure.AnyAsync(u => u.Code == good));
    }

    [Fact]
    public async Task Import_commit_adds_all_rows_in_one_step_with_one_audit_entry()
    {
        var root = Unique("ImpRoot ");
        var csv = Encoding.UTF8.GetBytes($"Name,ParentName\n{root} Child,{root}\n{root},\n");

        var dry = await AsAsync(Users.Inventory, sp => Svc<IImportService>(sp).DryRunAsync("categories", csv));
        Assert.True(dry.CanCommit, string.Join("; ", dry.Errors.Select(e => e.Message)));
        var result = await AsAsync(Users.Inventory, sp => Svc<IImportService>(sp).CommitAsync("categories", csv));

        Assert.Equal(2, result.Created);
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var child = await db.Categories.Include(c => c.ParentCategory).SingleAsync(c => c.Name == $"{root} Child");
        Assert.Equal(root, child.ParentCategory!.Name);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.Import && a.Summary.Contains("2")));
    }

    [Fact]
    public async Task Opening_stock_import_validates_rows_and_commit_is_available()
    {
        var product = await factory.CreateProductAsync();
        var csv = Encoding.UTF8.GetBytes($"Sku,WarehouseCode,Quantity,UnitCost\n{product.Sku},MAIN,1.5,2\nNOPE,MAIN,1,1\n");

        var dry = await AsAsync(Users.Inventory, sp => Svc<IImportService>(sp).DryRunAsync("opening-stock", csv));

        Assert.False(dry.CanCommit);
        Assert.Contains(dry.Errors, e => e.Row == 2 && e.Column == "Quantity"); // unit has no decimals
        Assert.Contains(dry.Errors, e => e.Row == 3 && e.Column == "Sku");
        var importer = await AsAsync(Users.Inventory, sp => Task.FromResult(Svc<IOpeningStockImporter>(sp).CommitAvailable));
        Assert.True(importer); // the adjustments module implements the commit (M3-09)
    }
}
