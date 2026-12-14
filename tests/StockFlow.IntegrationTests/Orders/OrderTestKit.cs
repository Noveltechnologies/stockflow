using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;
using StockFlow.Domain.Setup;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Orders;

/// <summary>Order tests get their own database (they post stock and change settings).</summary>
[CollectionDefinition(Name)]
public sealed class OrdersCollection : ICollectionFixture<StockFlowWebFactory>
{
    public const string Name = "orders";
}

/// <summary>
/// Arrange/act helpers for purchasing and sales tests: master data with unique codes (through the DbContext), and the
/// real order services called in a fresh operation scope per call (as a page or controller would).
/// </summary>
internal sealed class OrderTestKit(StockFlowWebFactory factory)
{
    public static string Unique(int length = 10) => Guid.NewGuid().ToString("N")[..length].ToUpperInvariant();

    // ------------------------------------------------------------------ master data

    public async Task<int> WarehouseIdAsync(string code)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await factory.Db(scope).Warehouses.Where(w => w.Code == code).Select(w => w.WarehouseId).SingleAsync();
    }

    public async Task<int> ProductAsync(bool allowsDecimal = true, decimal? purchasePrice = null)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var category = new Category { Name = "Orders " + Unique(16) };
        var unit = new UnitOfMeasure { Code = "O" + Unique(8), Name = "Order test unit", AllowsDecimal = allowsDecimal };
        db.Categories.Add(category);
        db.UnitsOfMeasure.Add(unit);
        await db.SaveChangesAsync();
        var product = new Product
        {
            Sku = "OT-" + Unique(12), Name = "Order test product", CategoryId = category.CategoryId, UnitOfMeasureId = unit.UnitOfMeasureId,
            DefaultPurchasePrice = purchasePrice,
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.ProductId;
    }

    public async Task<int> SupplierAsync()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var supplier = new Supplier { Code = "SUP" + Unique(10), Name = "Order test supplier " + Unique(6), City = "Harbour" };
        db.Suppliers.Add(supplier);
        await db.SaveChangesAsync();
        return supplier.SupplierId;
    }

    public async Task<int> CustomerAsync()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var customer = new Customer
        {
            Code = "CUS" + Unique(10), Name = "Order test customer " + Unique(6),
            ShippingAddressLine1 = "12 Dock Road", ShippingCity = "Portsmouth", ShippingPostalCode = "PO1 1AA", ShippingCountry = "UK",
        };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return customer.CustomerId;
    }

    public async Task SetProductActiveAsync(int productId, bool active)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        await db.Products.Where(p => p.ProductId == productId).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, active));
    }

    /// <summary>Runs <paramref name="body"/> with changed company settings and restores them afterwards.</summary>
    public async Task WithSettingsAsync(decimal? threshold, decimal? tolerance, Func<Task> body, decimal? defaultTax = null)
    {
        decimal oldThreshold, oldTolerance, oldTax;
        await using (var scope = await factory.ScopeForAsync(Users.Admin))
        {
            var db = factory.Db(scope);
            var s = await db.CompanySettings.SingleAsync(x => x.Id == CompanySetting.SingletonId);
            (oldThreshold, oldTolerance, oldTax) = (s.PoApprovalThreshold, s.ReceiptTolerancePercent, s.DefaultTaxRatePercent);
            if (threshold is { } t) s.PoApprovalThreshold = t;
            if (tolerance is { } tol) s.ReceiptTolerancePercent = tol;
            if (defaultTax is { } tax) s.DefaultTaxRatePercent = tax;
            await db.SaveChangesAsync();
        }
        try
        {
            await body();
        }
        finally
        {
            await using var scope = await factory.ScopeForAsync(Users.Admin);
            var db = factory.Db(scope);
            var s = await db.CompanySettings.SingleAsync(x => x.Id == CompanySetting.SingletonId);
            (s.PoApprovalThreshold, s.ReceiptTolerancePercent, s.DefaultTaxRatePercent) = (oldThreshold, oldTolerance, oldTax);
            await db.SaveChangesAsync();
        }
    }

    // ------------------------------------------------------------------ service calls

    public async Task<T> As<TService, T>(string user, Func<TService, Task<T>> call) where TService : notnull
    {
        await using var scope = await factory.ScopeForAsync(user);
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public async Task As<TService>(string user, Func<TService, Task> call) where TService : notnull
    {
        await using var scope = await factory.ScopeForAsync(user);
        await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public Task<T> Po<T>(string user, Func<IPurchaseOrderService, Task<T>> call) => As(user, call);
    public Task<T> Grn<T>(string user, Func<IGoodsReceiptService, Task<T>> call) => As(user, call);
    public Task<T> So<T>(string user, Func<ISalesOrderService, Task<T>> call) => As(user, call);
    public Task<T> Dsp<T>(string user, Func<ISalesDispatchService, Task<T>> call) => As(user, call);

    public static async Task<DomainException> FailsAsync(Func<Task> call, string code)
    {
        var ex = await Assert.ThrowsAnyAsync<DomainException>(call);
        Assert.True(ex.Code == code, $"Expected {code}, got {ex.Code}: {ex.Message}");
        return ex;
    }

    // ------------------------------------------------------------------ documents

    public static PurchaseOrderSaveRequest PoRequest(int supplierId, int warehouseId, params (int ProductId, decimal Qty, decimal Price, decimal Disc, decimal Tax)[] lines) => new()
    {
        SupplierId = supplierId,
        WarehouseId = warehouseId,
        Lines = lines.Select(l => new PurchaseOrderLineRequest
        {
            ProductId = l.ProductId, Quantity = l.Qty, UnitPrice = l.Price, DiscountPercent = l.Disc, TaxRatePercent = l.Tax,
        }).ToList(),
    };

    /// <summary>A Draft PO created by the Purchase Manager (warehouse must be MAIN or NORTH).</summary>
    public async Task<PurchaseOrderDto> DraftPoAsync(int warehouseId, params (int ProductId, decimal Qty, decimal Price)[] lines)
    {
        var supplier = await SupplierAsync();
        return await Po(Users.Purchasing, s => s.CreateAsync(PoRequest(supplier, warehouseId, lines.Select(l => (l.ProductId, l.Qty, l.Price, 0m, 0m)).ToArray())));
    }

    /// <summary>A PO submitted by the Purchase Manager and, when above the threshold, approved by the Inventory Manager.</summary>
    public async Task<PurchaseOrderDto> ApprovedPoAsync(int warehouseId, params (int ProductId, decimal Qty, decimal Price)[] lines)
    {
        var po = await DraftPoAsync(warehouseId, lines);
        po = await Po(Users.Purchasing, s => s.SubmitAsync(po.PurchaseOrderId, po.RowVersion));
        if (po.Status == Domain.Enums.PurchaseOrderStatus.Submitted)
            po = await Po(Users.Inventory, s => s.ApproveAsync(po.PurchaseOrderId, po.RowVersion));
        return po;
    }

    public async Task<GoodsReceiptDto> DraftReceiptAsync(PurchaseOrderDto po, string user, params (int PoLineId, decimal Qty)[] lines) =>
        await Grn(user, s => s.CreateAsync(new GoodsReceiptSaveRequest
        {
            PurchaseOrderId = po.PurchaseOrderId,
            SupplierDeliveryNote = "DN-" + Unique(6),
            Lines = lines.Select(l => new GoodsReceiptLineRequest { PurchaseOrderLineId = l.PoLineId, Quantity = l.Qty }).ToList(),
        }));

    public async Task<GoodsReceiptDto> ReceiveAsync(PurchaseOrderDto po, params (int PoLineId, decimal Qty)[] lines)
    {
        var draft = await DraftReceiptAsync(po, Users.Inventory, lines);
        return await Grn(Users.Inventory, s => s.PostAsync(draft.GoodsReceiptId, draft.RowVersion, Guid.NewGuid()));
    }

    /// <summary>Puts stock on hand through a real PO and goods receipt.</summary>
    public async Task<(PurchaseOrderDto Po, GoodsReceiptDto Receipt)> StockAsync(int warehouseId, int productId, decimal quantity, decimal price = 10m)
    {
        var po = await ApprovedPoAsync(warehouseId, (productId, quantity, price));
        var receipt = await ReceiveAsync(po, (po.Lines[0].PurchaseOrderLineId, quantity));
        return (po, receipt);
    }

    public async Task<SalesOrderDto> DraftSoAsync(int warehouseId, params (int ProductId, decimal Qty)[] lines)
    {
        var customer = await CustomerAsync();
        return await So(Users.Sales, s => s.CreateAsync(new SalesOrderSaveRequest
        {
            CustomerId = customer,
            WarehouseId = warehouseId,
            Lines = lines.Select(l => new SalesOrderLineRequest { ProductId = l.ProductId, Quantity = l.Qty, UnitPrice = 20m, TaxRatePercent = 0 }).ToList(),
        }));
    }

    public async Task<SalesOrderDto> ConfirmedSoAsync(int warehouseId, params (int ProductId, decimal Qty)[] lines)
    {
        var so = await DraftSoAsync(warehouseId, lines);
        return await So(Users.Sales, s => s.ConfirmAsync(so.SalesOrderId, so.RowVersion));
    }

    public async Task<SalesDispatchDto> DraftDispatchAsync(SalesOrderDto so, params (int SoLineId, decimal Qty)[] lines) =>
        await Dsp(Users.Inventory, s => s.CreateAsync(new SalesDispatchSaveRequest
        {
            SalesOrderId = so.SalesOrderId,
            CarrierReference = "TRK-" + Unique(6),
            Lines = lines.Select(l => new SalesDispatchLineRequest { SalesOrderLineId = l.SoLineId, Quantity = l.Qty }).ToList(),
        }));

    public async Task<SalesDispatchDto> DispatchAsync(SalesOrderDto so, params (int SoLineId, decimal Qty)[] lines)
    {
        var draft = await DraftDispatchAsync(so, lines);
        return await Dsp(Users.Inventory, s => s.PostAsync(draft.SalesDispatchId, draft.RowVersion, Guid.NewGuid()));
    }

    // ------------------------------------------------------------------ reads

    public async Task<(decimal OnHand, decimal Reserved)> BalanceAsync(int productId, int warehouseId)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var row = await factory.Db(scope).InventoryBalances.AsNoTracking()
            .Where(b => b.ProductId == productId && b.WarehouseId == warehouseId)
            .Select(b => new { b.QuantityOnHand, b.QuantityReserved }).FirstOrDefaultAsync();
        return (row?.QuantityOnHand ?? 0, row?.QuantityReserved ?? 0);
    }

    public async Task<decimal> AverageCostAsync(int productId)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await factory.Db(scope).Products.AsNoTracking().Where(p => p.ProductId == productId).Select(p => p.AverageCost).SingleAsync();
    }

    public async Task<int> CountAsync<TEntity>(Func<IQueryable<TEntity>, IQueryable<TEntity>> filter) where TEntity : class
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await filter(factory.Db(scope).Set<TEntity>().AsNoTracking()).CountAsync();
    }
}
