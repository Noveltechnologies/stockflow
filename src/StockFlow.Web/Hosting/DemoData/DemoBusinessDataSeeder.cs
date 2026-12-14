using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Categories;
using StockFlow.Application.MasterData.Partners;
using StockFlow.Application.MasterData.Products;
using StockFlow.Application.MasterData.Units;
using StockFlow.Application.MasterData.Warehouses;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Application.Transfers.Contracts;
using StockFlow.Domain.Enums;

namespace StockFlow.Web.Hosting.DemoData;

/// <summary>
/// Development-only demo business data (UI-R6 volumes): units, categories, 40 products, 10 suppliers, 15 customers,
/// opening stock in MAIN/NORTH/SOUTH, 20 purchase orders, 20 sales orders, 10 transfers and 10 adjustments covering every
/// status, with goods receipts and dispatches (one of each reversed). Everything goes through the real Application
/// services acting as the demo user who would do it in real life, so ledger rows, balances, average cost, reservations,
/// numbering, statuses and audit rows are genuine. Skipped when any product exists (idempotent).
/// <para>
/// Runs only from Program.InitializeDatabaseAsync in the Development environment with
/// <c>StockFlow:SeedDemoData</c> = true. It is not registered in DI; it impersonates users through
/// <see cref="IPrincipalAccessor"/> in its own scopes (each service call is an operation scope with that principal).
/// </para>
/// </summary>
public sealed class DemoBusinessDataSeeder(IServiceScopeFactory scopes, ILogger<DemoBusinessDataSeeder> logger)
{
    public const string SettingKey = "StockFlow:SeedDemoData";

    private const string Admin = "admin@stockflow.local";
    private const string Inventory = "inventory@stockflow.local";
    private const string WarehouseMain = "warehouse@stockflow.local";   // MAIN
    private const string WarehouseNorth = "warehouse2@stockflow.local"; // NORTH
    private const string Purchasing = "purchasing@stockflow.local";     // MAIN, NORTH
    private const string Sales = "sales@stockflow.local";               // MAIN, SOUTH

    private readonly ConcurrentDictionary<string, ClaimsPrincipal> _principals = new();
    private readonly Dictionary<string, int> _warehouses = new();
    private readonly Dictionary<string, ProductSpec> _products = new();
    private readonly Dictionary<string, int> _productIds = new();
    private readonly List<int> _suppliers = [];
    private readonly List<int> _customers = [];
    private DateOnly _today;

    private sealed record ProductSpec(string Sku, string Name, string Category, string Unit, decimal Min, decimal Cost, decimal Price, bool Low = false);

    // ------------------------------------------------------------------ entry point

    public async Task SeedAsync(CancellationToken ct = default)
    {
        var existing = await As<IProductService, PagedResult<ProductListItemDto>>(Admin,
            s => s.ListAsync(new ProductFilter { Status = ActiveFilter.All }, new PageRequest(1, 1), ct));
        if (existing.TotalCount > 0)
        {
            logger.LogInformation("Demo business data skipped: products already exist");
            return;
        }

        logger.LogInformation("Seeding demo business data through the application services...");
        _today = DateOnly.FromDateTime(DateTime.UtcNow);
        var warehouses = await As<IWarehouseService, PagedResult<WarehouseListItemDto>>(Admin, s => s.ListAsync(new WarehouseFilter(), new PageRequest(1, 100), ct));
        foreach (var w in warehouses.Items) _warehouses[w.Code] = w.WarehouseId;

        await MasterDataAsync(ct);
        await OpeningStockAsync(ct);
        await PurchaseOrdersAsync(ct);
        await TransfersAsync(ct);
        await AdjustmentsAsync(ct);
        await SalesOrdersAsync(ct);
        logger.LogInformation("Demo business data seeded: {Products} products, {Suppliers} suppliers, {Customers} customers, 20 POs, 20 SOs, 10 transfers, 13 adjustments",
            _productIds.Count, _suppliers.Count, _customers.Count);
    }

    // ------------------------------------------------------------------ master data

    private static readonly ProductSpec[] ProductSpecs =
    [
        new("SKU-1001", "Steel bolt M8×40", "Bolts", "PCS", 200, 0.18m, 0.35m),
        new("SKU-1002", "Steel bolt M10×50", "Bolts", "PCS", 150, 0.26m, 0.49m),
        new("SKU-1003", "Steel bolt M12×60", "Bolts", "PCS", 100, 0.41m, 0.78m),
        new("SKU-1004", "Carriage bolt M8×60", "Bolts", "PCS", 100, 0.22m, 0.42m),
        new("SKU-1005", "Stainless bolt M6×30", "Bolts", "PCS", 150, 0.31m, 0.59m),
        new("SKU-1188", "Hex nut M8", "Nuts", "PCS", 300, 0.05m, 0.11m),
        new("SKU-1189", "Hex nut M10", "Nuts", "PCS", 200, 0.07m, 0.15m),
        new("SKU-1190", "Nyloc nut M8", "Nuts", "PCS", 200, 0.09m, 0.19m),
        new("SKU-1191", "Wing nut M6", "Nuts", "PCS", 80, 0.12m, 0.26m, Low: true),
        new("SKU-1210", "Washer M8 zinc", "Washers", "PCS", 300, 0.03m, 0.07m),
        new("SKU-1211", "Washer M10 zinc", "Washers", "PCS", 200, 0.04m, 0.09m),
        new("SKU-1212", "Spring washer M8", "Washers", "PCS", 150, 0.04m, 0.09m),
        new("SKU-1213", "Fender washer M6 (box of 100)", "Washers", "BOX", 10, 4.20m, 7.90m),
        new("SKU-2040", "Packing tape 48 mm", "Tape", "ROLL", 60, 1.35m, 2.60m),
        new("SKU-2041", "Packing tape 72 mm", "Tape", "ROLL", 40, 1.95m, 3.70m),
        new("SKU-2042", "Masking tape 25 mm", "Tape", "ROLL", 30, 0.95m, 1.90m),
        new("SKU-2043", "Fragile printed tape 48 mm", "Tape", "ROLL", 40, 1.80m, 3.40m, Low: true),
        new("SKU-2201", "Cable tie 200 mm (pack of 100)", "Ties", "BOX", 25, 2.10m, 4.20m),
        new("SKU-2202", "Cable tie 300 mm (pack of 100)", "Ties", "BOX", 20, 3.10m, 5.90m),
        new("SKU-2203", "Reusable cable tie 250 mm (pack of 50)", "Ties", "BOX", 10, 5.40m, 9.90m),
        new("SKU-2204", "Hook-and-loop strap 20 mm", "Ties", "ROLL", 10, 6.80m, 12.50m),
        new("SKU-3310", "Pallet wrap 500 mm", "Wrap", "ROLL", 40, 9.80m, 16.90m),
        new("SKU-3311", "Pallet wrap 450 mm pre-stretched", "Wrap", "ROLL", 20, 8.60m, 14.90m),
        new("SKU-3312", "Bubble wrap 750 mm × 50 m", "Wrap", "ROLL", 20, 14.50m, 24.90m, Low: true),
        new("SKU-3313", "Kraft paper roll 900 mm", "Wrap", "ROLL", 10, 22.00m, 36.00m),
        new("SKU-3314", "Stretch film hand roll 100 mm", "Wrap", "ROLL", 30, 2.40m, 4.50m),
        new("SKU-4105", "Safety gloves L", "Safety", "PCS", 100, 1.60m, 3.20m),
        new("SKU-4106", "Safety gloves M", "Safety", "PCS", 100, 1.60m, 3.20m),
        new("SKU-4410", "Hi-vis vest XL", "Safety", "PCS", 30, 2.90m, 5.90m),
        new("SKU-4411", "Hi-vis vest L", "Safety", "PCS", 30, 2.90m, 5.90m),
        new("SKU-4520", "Safety glasses clear", "Safety", "PCS", 50, 2.20m, 4.50m),
        new("SKU-4530", "Ear plugs (box of 200 pairs)", "Safety", "BOX", 8, 18.00m, 32.00m, Low: true),
        new("SKU-4610", "Hard hat white", "Safety", "PCS", 20, 6.50m, 12.90m),
        new("SKU-5002", "Lubricant spray 400 ml", "Chemicals", "PCS", 60, 3.10m, 5.90m),
        new("SKU-5150", "Degreaser 5 L", "Chemicals", "PCS", 20, 14.20m, 24.90m),
        new("SKU-5151", "Degreaser concentrate (bulk)", "Chemicals", "L", 100, 2.40m, 4.30m),
        new("SKU-5210", "Hand cleaner 4.5 L", "Chemicals", "PCS", 15, 9.40m, 16.50m, Low: true),
        new("SKU-5300", "Absorbent granules", "Chemicals", "KG", 100, 0.85m, 1.70m),
        new("SKU-5310", "Cutting oil", "Chemicals", "L", 50, 3.60m, 6.40m),
        new("SKU-5400", "Citric descaler", "Chemicals", "KG", 25, 2.75m, 5.20m),
    ];

    private async Task MasterDataAsync(CancellationToken ct)
    {
        // Units and categories: Products.Manage (Inventory Manager).
        var units = new Dictionary<string, int>();
        foreach (var (code, name, dec) in new[] { ("PCS", "Pieces", false), ("BOX", "Box", false), ("ROLL", "Roll", false), ("KG", "Kilogram", true), ("L", "Litre", true) })
            units[code] = (await As<IUnitOfMeasureService, UnitOfMeasureDto>(Inventory, s => s.CreateAsync(new UnitOfMeasureSaveRequest(code, name, dec), ct))).UnitOfMeasureId;

        var categories = new Dictionary<string, int>();
        async Task Category(string name, string? parent) =>
            categories[name] = (await As<ICategoryService, CategoryDto>(Inventory,
                s => s.CreateAsync(new CategorySaveRequest(name, parent is null ? null : categories[parent]), ct))).CategoryId;
        await Category("Fasteners", null);
        foreach (var c in new[] { "Bolts", "Nuts", "Washers" }) await Category(c, "Fasteners");
        await Category("Packaging", null);
        foreach (var c in new[] { "Tape", "Ties", "Wrap" }) await Category(c, "Packaging");
        await Category("Safety", null);
        await Category("Chemicals", null);

        var barcode = 5012345000010L;
        foreach (var p in ProductSpecs)
        {
            var dto = await As<IProductService, ProductDto>(Inventory, s => s.CreateAsync(new ProductSaveRequest
            {
                Sku = p.Sku, Name = p.Name, CategoryId = categories[p.Category], UnitOfMeasureId = units[p.Unit],
                Barcode = (barcode += 13).ToString(System.Globalization.CultureInfo.InvariantCulture),
                MinimumStock = p.Min, DefaultPurchasePrice = p.Cost, DefaultSalesPrice = p.Price,
            }, ct));
            _products[p.Sku] = p;
            _productIds[p.Sku] = dto.ProductId;
        }

        // Suppliers: Suppliers.Manage (Purchase Manager).
        (string Code, string Name, string Contact, string City, string Region)[] suppliers =
        [
            ("NORTHLINE", "Northline Fasteners Ltd", "Grace Whitfield", "Duluth", "MN"),
            ("PACKRIGHT", "Pack-Right Supplies", "Daniel Ortega", "Columbus", "OH"),
            ("SAFEGUARD", "SafeGuard Workwear Co.", "Hannah Brooks", "Charlotte", "NC"),
            ("CHEMCLEAN", "ChemClean Industrial", "Ravi Patel", "Houston", "TX"),
            ("BOLTWORKS", "Boltworks Manufacturing", "Samuel Kerr", "Cleveland", "OH"),
            ("ATLASPACK", "Atlas Packaging Group", "Mei Chen", "Atlanta", "GA"),
            ("METROIND", "Metro Industrial Supply", "Luis Romero", "Denver", "CO"),
            ("KEYSTONE", "Keystone Safety Products", "Olivia Grant", "Pittsburgh", "PA"),
            ("PACTAPE", "Pacific Tape & Label", "Ethan Moore", "Portland", "OR"),
            ("EVERGREEN", "Evergreen Chemicals Inc.", "Nora Lindqvist", "Tacoma", "WA"),
        ];
        var n = 0;
        foreach (var s in suppliers)
        {
            n++;
            var dto = await As<ISupplierService, SupplierDto>(Purchasing, x => x.CreateAsync(new SupplierSaveRequest
            {
                Code = s.Code, Name = s.Name, ContactPerson = s.Contact, Phone = $"+1 555 01{n:00}",
                Email = $"orders@{s.Code.ToLowerInvariant()}.example", AddressLine1 = $"{100 + n * 7} Industrial Parkway",
                City = s.City, Region = s.Region, PostalCode = $"{40000 + n * 113}", Country = "United States", TaxIdentifier = $"US-{91000000 + n * 7919}",
            }, ct));
            _suppliers.Add(dto.SupplierId);
        }

        // Customers: Customers.Manage (Sales Manager).
        (string Code, string Name, string Contact, string City, string Region)[] customers =
        [
            ("HARBOUR", "Harbour Logistics Ltd", "James Calder", "Springfield", "IL"),
            ("RIVERSIDE", "Riverside Construction", "Maria Alvarez", "Riverton", "WY"),
            ("SUMMITFM", "Summit Facilities Management", "Peter Novak", "Lakeside", "CA"),
            ("GREENFIELD", "Greenfield Farms Co-op", "Ruth Jensen", "Ames", "IA"),
            ("BAYVIEW", "Bayview Marine Services", "Tomás Silva", "Monterey", "CA"),
            ("CRESTLINE", "Crestline Auto Repair", "Kevin Doyle", "Springfield", "IL"),
            ("LAKESIDEWH", "Lakeside Warehousing", "Amy Fischer", "Lakeside", "CA"),
            ("IRONBRIDGE", "Ironbridge Engineering", "Owen Price", "Peoria", "IL"),
            ("OAKWOOD", "Oakwood Furniture Makers", "Sofia Marino", "Grand Rapids", "MI"),
            ("PINECREST", "Pinecrest Hospital Supplies", "Dr. Leah Ward", "San Diego", "CA"),
            ("METROTRANS", "Metro Transit Depot", "Carl Benson", "Chicago", "IL"),
            ("SUNRISE", "Sunrise Food Packers", "Ana Costa", "Fresno", "CA"),
            ("WESTGATE", "Westgate Retail Group", "Brian Hughes", "Sacramento", "CA"),
            ("NORTHSTAR", "Northstar Events", "Isla McKenzie", "Rockford", "IL"),
            ("REDWOOD", "Redwood Property Services", "Henry Tran", "Oakland", "CA"),
        ];
        n = 0;
        foreach (var c in customers)
        {
            n++;
            var dto = await As<ICustomerService, CustomerDto>(Sales, x => x.CreateAsync(new CustomerSaveRequest
            {
                Code = c.Code, Name = c.Name, ContactPerson = c.Contact, Phone = $"+1 555 02{n:00}", Email = $"purchasing@{c.Code.ToLowerInvariant()}.example",
                BillingAddressLine1 = $"{20 + n * 11} Commerce Street", BillingCity = c.City, BillingRegion = c.Region,
                BillingPostalCode = $"{60000 + n * 97}", BillingCountry = "United States", ShippingSameAsBilling = true,
            }, ct));
            _customers.Add(dto.CustomerId);
        }
    }

    // ------------------------------------------------------------------ opening stock (Inventory Manager, posts without approval)

    private async Task OpeningStockAsync(CancellationToken ct)
    {
        foreach (var (code, factor) in new[] { ("MAIN", 4m), ("NORTH", 2m), ("SOUTH", 1.5m) })
        {
            var lines = ProductSpecs.Select(p =>
            {
                var qty = p.Low ? Math.Round(p.Min * 0.3m) : Math.Round(p.Min * factor);
                return new AdjustmentLineRequest
                {
                    ProductId = _productIds[p.Sku], Mode = AdjustmentLineMode.Change, QuantityChange = Math.Max(qty, 1), UnitCost = Math.Round(p.Cost * 0.96m, 4),
                };
            }).ToList();
            var draft = await Adj(Inventory, s => s.CreateAsync(new AdjustmentSaveRequest
            {
                WarehouseId = _warehouses[code], Reason = AdjustmentReason.OpeningStock, Notes = $"Opening balances for {code} at go-live", Lines = lines,
            }, ct));
            await Adj(Inventory, s => s.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, Guid.NewGuid(), ct));
        }
    }

    // ------------------------------------------------------------------ purchasing

    private async Task PurchaseOrdersAsync(CancellationToken ct)
    {
        // supplier index → products it sells
        string[] fasteners = ["SKU-1001", "SKU-1002", "SKU-1003", "SKU-1004", "SKU-1005", "SKU-1188", "SKU-1189", "SKU-1190", "SKU-1191", "SKU-1210", "SKU-1211", "SKU-1212", "SKU-1213"];
        string[] packaging = ["SKU-2040", "SKU-2041", "SKU-2042", "SKU-2043", "SKU-2201", "SKU-2202", "SKU-2203", "SKU-2204", "SKU-3310", "SKU-3311", "SKU-3312", "SKU-3313", "SKU-3314"];
        string[] safety = ["SKU-4105", "SKU-4106", "SKU-4410", "SKU-4411", "SKU-4520", "SKU-4530", "SKU-4610"];
        string[] chemicals = ["SKU-5002", "SKU-5150", "SKU-5151", "SKU-5210", "SKU-5300", "SKU-5310", "SKU-5400"];

        PurchaseOrderSaveRequest Po(int supplier, string warehouse, int daysAgo, decimal scale, params string[] skus) => new()
        {
            SupplierId = _suppliers[supplier], WarehouseId = _warehouses[warehouse], OrderDate = _today.AddDays(-daysAgo),
            ExpectedDate = _today.AddDays(-daysAgo + 10), SupplierReference = $"Q-{2600 + daysAgo * 3 + supplier}",
            Lines = skus.Select(sku => new PurchaseOrderLineRequest
            {
                ProductId = _productIds[sku], Quantity = OrderQty(sku, scale), UnitPrice = _products[sku].Cost, DiscountPercent = sku.EndsWith('0') ? 2.5m : 0,
            }).ToList(),
        };

        // Draft (one rejected back to Draft with a reason)
        await CreatePo(Po(0, "MAIN", 2, 2, fasteners[0], fasteners[5], fasteners[9]));
        await CreatePo(Po(1, "NORTH", 1, 1, packaging[0], packaging[4]));
        var rejected = await SubmitPo(await CreatePo(Po(5, "MAIN", 6, 40, packaging[8], packaging[10], packaging[11])));
        await PoAs(Inventory, s => s.RejectAsync(rejected.PurchaseOrderId, "Quantities too high for current demand; split into two deliveries.", rejected.RowVersion, ct));

        // Submitted (above the 5,000 approval threshold, awaiting approval)
        await SubmitPo(await CreatePo(Po(4, "MAIN", 3, 120, fasteners[0], fasteners[1], fasteners[2], fasteners[3])));
        await SubmitPo(await CreatePo(Po(3, "NORTH", 2, 25, chemicals[1], chemicals[2], chemicals[4])));
        await SubmitPo(await CreatePo(Po(2, "MAIN", 1, 30, safety[0], safety[1], safety[2], safety[4])));

        // Approved: auto-approved below the threshold, or approved by the Inventory Manager
        var autoApproved = await SubmitPo(await CreatePo(Po(0, "NORTH", 8, 1, fasteners[5], fasteners[9])));
        await GrnAs(WarehouseNorth, s => s.CreateAsync(new GoodsReceiptSaveRequest
        {
            PurchaseOrderId = autoApproved.PurchaseOrderId, SupplierDeliveryNote = "DN-77120", Notes = "Counted, waiting for the second pallet",
            Lines = [new GoodsReceiptLineRequest { PurchaseOrderLineId = autoApproved.Lines[0].PurchaseOrderLineId, Quantity = autoApproved.Lines[0].QuantityOrdered }],
        }, ct)); // draft receipt
        await SubmitPo(await CreatePo(Po(9, "MAIN", 5, 1, chemicals[0], chemicals[3])));
        await ApprovePo(await SubmitPo(await CreatePo(Po(6, "MAIN", 4, 40, fasteners[6], fasteners[7], safety[6]))));

        // Partially received
        foreach (var (supplier, warehouse, days, skus) in new[]
        {
            (1, "MAIN", 12, new[] { packaging[0], packaging[1], packaging[4] }),
            (7, "NORTH", 10, new[] { safety[2], safety[3] }),
            (8, "MAIN", 9, new[] { packaging[2], packaging[3] }),
        })
        {
            var po = await ApprovedPo(Po(supplier, warehouse, days, 2, skus));
            await Receive(po, warehouse, 0.5m);
        }

        // Fully received (the last one has a reversed receipt and was received again)
        foreach (var (supplier, warehouse, days, skus) in new[]
        {
            (0, "MAIN", 30, new[] { fasteners[0], fasteners[5], fasteners[9] }),
            (5, "NORTH", 26, new[] { packaging[8], packaging[9] }),
            (9, "MAIN", 21, new[] { chemicals[0], chemicals[4], chemicals[5] }),
        })
        {
            var po = await ApprovedPo(Po(supplier, warehouse, days, 2, skus));
            await Receive(po, warehouse, 1m);
        }
        var reversedPo = await ApprovedPo(Po(4, "MAIN", 18, 2, fasteners[1], fasteners[10]));
        await Receive(reversedPo, "MAIN", 0.5m);
        var wrong = await Receive(reversedPo, "MAIN", 1m);
        await GrnAs(Inventory, s => s.ReverseAsync(wrong.GoodsReceiptId, "Posted against the wrong delivery note; recounted and received again.", wrong.RowVersion, Guid.NewGuid(), ct));
        await Receive(reversedPo, "MAIN", 1m);

        // Closed: partially received, then short-closed by the Inventory Manager
        foreach (var (supplier, warehouse, days, skus) in new[]
        {
            (3, "MAIN", 40, new[] { chemicals[1], chemicals[6] }),
            (2, "NORTH", 35, new[] { safety[0], safety[5] }),
        })
        {
            var po = await ApprovedPo(Po(supplier, warehouse, days, 2, skus));
            await Receive(po, warehouse, 0.6m);
            var current = await PoAs(Purchasing, s => s.GetAsync(po.PurchaseOrderId, ct));
            await PoAs(Inventory, s => s.CloseAsync(po.PurchaseOrderId, "Supplier discontinued the remaining quantity.", current.RowVersion, ct));
        }

        // Cancelled: one from Draft, one after approval
        var cancelDraft = await CreatePo(Po(6, "NORTH", 15, 1, fasteners[11], fasteners[12]));
        await PoAs(Purchasing, s => s.CancelAsync(cancelDraft.PurchaseOrderId, "Duplicate of an earlier order.", cancelDraft.RowVersion, ct));
        var cancelApproved = await ApprovedPo(Po(8, "MAIN", 14, 1, packaging[5], packaging[6]));
        await PoAs(Purchasing, s => s.CancelAsync(cancelApproved.PurchaseOrderId, "Supplier could not meet the delivery date.", cancelApproved.RowVersion, ct));

        async Task<PurchaseOrderDto> ApprovedPo(PurchaseOrderSaveRequest request)
        {
            var po = await SubmitPo(await CreatePo(request));
            return po.Status == PurchaseOrderStatus.Submitted ? await ApprovePo(po) : po;
        }
    }

    private decimal OrderQty(string sku, decimal scale)
    {
        var p = _products[sku];
        var rounded = Math.Round(p.Min * scale / 10m, MidpointRounding.AwayFromZero) * 10m;
        return rounded > 0 ? rounded : Math.Max(1, Math.Round(p.Min * scale));
    }

    private Task<PurchaseOrderDto> CreatePo(PurchaseOrderSaveRequest request) => PoAs(Purchasing, s => s.CreateAsync(request));

    private Task<PurchaseOrderDto> SubmitPo(PurchaseOrderDto po) => PoAs(Purchasing, s => s.SubmitAsync(po.PurchaseOrderId, po.RowVersion));

    private Task<PurchaseOrderDto> ApprovePo(PurchaseOrderDto po) => PoAs(Inventory, s => s.ApproveAsync(po.PurchaseOrderId, po.RowVersion));

    /// <summary>Receives <paramref name="share"/> of each line's outstanding quantity (1 = everything outstanding) and posts it.</summary>
    private async Task<GoodsReceiptDto> Receive(PurchaseOrderDto po, string warehouse, decimal share)
    {
        var user = warehouse == "NORTH" ? WarehouseNorth : WarehouseMain;
        var current = await PoAs(user, s => s.GetAsync(po.PurchaseOrderId));
        var lines = current.Lines
            .Select(l => new GoodsReceiptLineRequest
            {
                PurchaseOrderLineId = l.PurchaseOrderLineId,
                Quantity = share >= 1 ? l.QuantityOrdered - l.QuantityReceived : Math.Max(1, Math.Floor((l.QuantityOrdered - l.QuantityReceived) * share)),
            })
            .Where(l => l.Quantity > 0).ToList();
        var draft = await GrnAs(user, s => s.CreateAsync(new GoodsReceiptSaveRequest
        {
            PurchaseOrderId = po.PurchaseOrderId, SupplierDeliveryNote = $"DN-{70000 + po.PurchaseOrderId * 17 + lines.Count}", Lines = lines,
        }));
        return await GrnAs(user, s => s.PostAsync(draft.GoodsReceiptId, draft.RowVersion, Guid.NewGuid()));
    }

    // ------------------------------------------------------------------ transfers

    private async Task TransfersAsync(CancellationToken ct)
    {
        int W(string code) => _warehouses[code];
        TransferSaveRequest T(string from, string to, string notes, params (string Sku, decimal Qty)[] lines) => new()
        {
            SourceWarehouseId = W(from), DestinationWarehouseId = W(to), Notes = notes,
            Lines = lines.Select(l => new TransferLineRequest(_productIds[l.Sku], l.Qty)).ToList(),
        };
        static string Requester(string from) => from == "NORTH" ? WarehouseNorth : WarehouseMain;
        static string Handler(string code) => code switch { "NORTH" => WarehouseNorth, "MAIN" => WarehouseMain, _ => Inventory };

        async Task<TransferDto> Create(TransferSaveRequest r, string from) => await TrfAs(Requester(from), s => s.CreateAsync(r, ct));
        async Task<TransferDto> Submit(TransferDto t, string from) => await TrfAs(Requester(from), s => s.SubmitAsync(t.StockTransferId, t.RowVersion, ct));
        async Task<TransferDto> Approve(TransferDto t) => await TrfAs(Inventory, s => s.ApproveAsync(t.StockTransferId, t.RowVersion, ct));
        async Task<TransferDto> Approved(TransferSaveRequest r, string from) => await Approve(await Submit(await Create(r, from), from));
        async Task<TransferDto> Dispatch(TransferDto t, string from, decimal share = 1m) => await TrfAs(Handler(from), s => s.DispatchAsync(t.StockTransferId,
            new TransferDispatchRequest(t.Lines.Select((l, i) => new TransferDispatchLine(l.StockTransferItemId, i == 0 ? Math.Floor(l.QuantityRequested * share) : l.QuantityRequested)).ToList(), t.RowVersion),
            Guid.NewGuid(), ct));
        async Task<TransferDto> Receive(TransferDto t, string to, decimal shortBy = 0) => await TrfAs(Handler(to), s => s.ReceiveAsync(t.StockTransferId,
            new TransferReceiveRequest(t.Lines.Select((l, i) => new TransferReceiveLine(l.StockTransferItemId, i == 0 ? l.QuantityDispatched - shortBy : l.QuantityDispatched,
                i == 0 && shortBy > 0 ? "Carton crushed in transit; damaged units written off at the destination." : null)).ToList(), t.RowVersion),
            Guid.NewGuid(), ct));

        // Draft, rejected back to the requester with a reason
        var rejected = await Submit(await Create(T("MAIN", "NORTH", "Weekly top-up for North Depot", ("SKU-1001", 400), ("SKU-1188", 400)), "MAIN"), "MAIN");
        await TrfAs(Inventory, s => s.RejectAsync(rejected.StockTransferId, "North still has three weeks of bolts; send half.", rejected.RowVersion, ct));
        // Submitted x2
        await Submit(await Create(T("MAIN", "SOUTH", "Restock South Depot packaging", ("SKU-2040", 60), ("SKU-3310", 30)), "MAIN"), "MAIN");
        await Submit(await Create(T("NORTH", "MAIN", "Return surplus safety stock", ("SKU-4105", 40), ("SKU-4106", 40)), "NORTH"), "NORTH");
        // Approved
        await Approved(T("MAIN", "NORTH", "Chemicals for the North maintenance contract", ("SKU-5002", 30), ("SKU-5150", 10)), "MAIN");
        // In transit x2 (the second dispatched short; the remainder is dropped)
        await Dispatch(await Approved(T("MAIN", "NORTH", "Fasteners for the Riverton job", ("SKU-1002", 120), ("SKU-1189", 200)), "MAIN"), "MAIN");
        await Dispatch(await Approved(T("NORTH", "MAIN", "Tape back to Main for the holiday peak", ("SKU-2041", 30), ("SKU-2042", 20)), "NORTH"), "NORTH", 0.5m);
        // Variance review (received short, waiting for the Inventory Manager)
        var variance = await Dispatch(await Approved(T("MAIN", "NORTH", "Pallet wrap for North", ("SKU-3311", 20), ("SKU-3314", 30)), "MAIN"), "MAIN");
        await Receive(variance, "NORTH", 2);
        // Received x2 (one with a variance acknowledged)
        var received = await Dispatch(await Approved(T("NORTH", "MAIN", "Washers to Main", ("SKU-1210", 200), ("SKU-1211", 150)), "NORTH"), "NORTH");
        await Receive(received, "MAIN");
        var acknowledged = await Dispatch(await Approved(T("MAIN", "NORTH", "Safety kit for the North site team", ("SKU-4410", 20), ("SKU-4520", 30)), "MAIN"), "MAIN");
        var review = await Receive(acknowledged, "NORTH", 1);
        await TrfAs(Inventory, s => s.AcknowledgeVarianceAsync(review.StockTransferId, "One vest missing from the carton; claim raised with the carrier.", review.RowVersion, ct));
        // Cancelled
        var cancelled = await Create(T("NORTH", "MAIN", "Duplicate request", ("SKU-5300", 50)), "NORTH");
        await TrfAs(WarehouseNorth, s => s.CancelAsync(cancelled.StockTransferId, "Raised twice by mistake.", cancelled.RowVersion, ct));
    }

    // ------------------------------------------------------------------ adjustments

    private async Task AdjustmentsAsync(CancellationToken ct)
    {
        AdjustmentSaveRequest A(string warehouse, AdjustmentReason reason, string notes, params (string Sku, decimal Change)[] lines) => new()
        {
            WarehouseId = _warehouses[warehouse], Reason = reason, Notes = notes,
            Lines = lines.Select(l => new AdjustmentLineRequest { ProductId = _productIds[l.Sku], Mode = AdjustmentLineMode.Change, QuantityChange = l.Change }).ToList(),
        };
        async Task<AdjustmentDto> Draft(string user, AdjustmentSaveRequest r) => await Adj(user, s => s.CreateAsync(r, ct));
        async Task<AdjustmentDto> Submitted(string user, AdjustmentSaveRequest r)
        {
            var d = await Draft(user, r);
            return await Adj(user, s => s.SubmitAsync(d.StockAdjustmentId, d.RowVersion, Guid.NewGuid(), ct));
        }
        async Task<AdjustmentDto> Approve(AdjustmentDto a) => await Adj(Inventory, s => s.ApproveAsync(a.StockAdjustmentId, a.RowVersion, Guid.NewGuid(), ct));

        // Draft x2: a stock count in progress, and one rejected back with a reason
        await Adj(WarehouseMain, s => s.CreateAsync(new AdjustmentSaveRequest
        {
            WarehouseId = _warehouses["MAIN"], Reason = AdjustmentReason.CountCorrection, Notes = "Cycle count aisle 4 (in progress)",
            Lines =
            [
                new AdjustmentLineRequest { ProductId = _productIds["SKU-1003"], Mode = AdjustmentLineMode.Counted, CountedQuantity = 395 },
                new AdjustmentLineRequest { ProductId = _productIds["SKU-1004"], Mode = AdjustmentLineMode.Counted, CountedQuantity = 402 },
            ],
        }, ct));
        var rejected = await Submitted(WarehouseNorth, A("NORTH", AdjustmentReason.Damaged, "Forklift damage", ("SKU-3310", -6)));
        await Adj(Inventory, s => s.RejectAsync(rejected.StockAdjustmentId, "Attach the incident number and photos, then resubmit.", rejected.RowVersion, ct));
        // Submitted x2 (a decrease, and an increase above the 1,000 threshold)
        await Submitted(WarehouseMain, A("MAIN", AdjustmentReason.Damaged, "Water damage after the roof leak", ("SKU-2040", -12), ("SKU-2041", -8)));
        await Adj(WarehouseNorth, async s =>
        {
            var d = await s.CreateAsync(A("NORTH", AdjustmentReason.Found, "Unbooked pallet found behind racking", ("SKU-3312", 80)), ct);
            return await s.SubmitAsync(d.StockAdjustmentId, d.RowVersion, Guid.NewGuid(), ct);
        });
        // Posted x3 (small increase posts at once; decrease approved; Inventory Manager count in SOUTH)
        await Submitted(WarehouseMain, A("MAIN", AdjustmentReason.Found, "Found during cycle count", ("SKU-1190", 25)));
        await Approve(await Submitted(WarehouseNorth, A("NORTH", AdjustmentReason.Expired, "Shelf life exceeded", ("SKU-5310", -4.5m))));
        await Submitted(Inventory, A("SOUTH", AdjustmentReason.CountCorrection, "Year-end count correction", ("SKU-4105", 6), ("SKU-5300", 2.25m)));
        // Reversed (posted in error, reversed by the Inventory Manager)
        var posted = await Approve(await Submitted(WarehouseMain, A("MAIN", AdjustmentReason.LostOrStolen, "Missing after stock take", ("SKU-4610", -3))));
        await Adj(Inventory, s => s.ReverseAsync(posted.StockAdjustmentId, "Hard hats were found in the returns cage.", posted.RowVersion, Guid.NewGuid(), ct));
        // Cancelled x2 (a draft, and a submitted one withdrawn)
        var draftCancel = await Draft(WarehouseMain, A("MAIN", AdjustmentReason.Other, "Test entry", ("SKU-1212", 1)));
        await Adj(WarehouseMain, s => s.CancelAsync(draftCancel.StockAdjustmentId, "Created by mistake.", draftCancel.RowVersion, ct));
        var submittedCancel = await Submitted(WarehouseNorth, A("NORTH", AdjustmentReason.Damaged, "Crushed cartons", ("SKU-2201", -2)));
        await Adj(WarehouseNorth, s => s.CancelAsync(submittedCancel.StockAdjustmentId, "Cartons were repacked and sold.", submittedCancel.RowVersion, ct));
    }

    // ------------------------------------------------------------------ sales

    private async Task SalesOrdersAsync(CancellationToken ct)
    {
        var c = 0;
        SalesOrderSaveRequest So(string warehouse, int daysAgo, params (string Sku, decimal Qty)[] lines) => new()
        {
            CustomerId = _customers[c++ % _customers.Count], WarehouseId = _warehouses[warehouse], OrderDate = _today.AddDays(-daysAgo),
            RequestedDate = _today.AddDays(-daysAgo + 5), CustomerReference = $"PO-{48100 + c * 7}",
            Lines = lines.Select(l => new SalesOrderLineRequest
            {
                ProductId = _productIds[l.Sku], Quantity = l.Qty, UnitPrice = _products[l.Sku].Price, DiscountPercent = l.Qty >= 100 ? 5 : 0,
            }).ToList(),
        };
        async Task<SalesOrderDto> Create(SalesOrderSaveRequest r) => await SoAs(Sales, s => s.CreateAsync(r, ct));
        async Task<SalesOrderDto> Confirmed(SalesOrderSaveRequest r)
        {
            var so = await Create(r);
            return await SoAs(Sales, s => s.ConfirmAsync(so.SalesOrderId, so.RowVersion, ct));
        }
        async Task<SalesDispatchDto> Dispatch(SalesOrderDto so, string warehouse, decimal share, bool post = true)
        {
            var user = warehouse == "MAIN" ? WarehouseMain : Inventory;
            var current = await SoAs(user, s => s.GetAsync(so.SalesOrderId, ct));
            var lines = current.Lines.Select(l => new SalesDispatchLineRequest
            {
                SalesOrderLineId = l.SalesOrderLineId,
                Quantity = share >= 1 ? l.QuantityOrdered - l.QuantityDispatched : Math.Max(1, Math.Floor((l.QuantityOrdered - l.QuantityDispatched) * share)),
            }).Where(l => l.Quantity > 0).ToList();
            var draft = await DspAs(user, s => s.CreateAsync(new SalesDispatchSaveRequest
            {
                SalesOrderId = so.SalesOrderId, CarrierReference = $"1Z{so.SalesOrderId:000}{lines.Count}48{(int)(share * 100):000}", Lines = lines,
            }, ct));
            return post ? await DspAs(user, s => s.PostAsync(draft.SalesDispatchId, draft.RowVersion, Guid.NewGuid(), ct)) : draft;
        }

        // Draft x4
        await Create(So("MAIN", 1, ("SKU-1001", 150), ("SKU-1188", 150), ("SKU-1210", 150)));
        await Create(So("SOUTH", 1, ("SKU-2040", 24)));
        await Create(So("MAIN", 0, ("SKU-4105", 40), ("SKU-4410", 10)));
        await Create(So("SOUTH", 2, ("SKU-5002", 12), ("SKU-5150", 4)));
        // Confirmed x4 (stock reserved; one has a draft dispatch)
        var withDraft = await Confirmed(So("MAIN", 3, ("SKU-3310", 20), ("SKU-2201", 10)));
        await Dispatch(withDraft, "MAIN", 1, post: false);
        await Confirmed(So("SOUTH", 2, ("SKU-1002", 60), ("SKU-1189", 60)));
        await Confirmed(So("MAIN", 4, ("SKU-4520", 20), ("SKU-4106", 30)));
        await Confirmed(So("SOUTH", 3, ("SKU-5300", 37.5m), ("SKU-5151", 20)));
        // Partially dispatched x4
        foreach (var (warehouse, days, lines) in new[]
        {
            ("MAIN", 6, new[] { ("SKU-1003", 100m), ("SKU-1190", 120m) }),
            ("SOUTH", 7, new[] { ("SKU-2042", 20m), ("SKU-2041", 20m) }),
            ("MAIN", 8, new[] { ("SKU-3314", 40m), ("SKU-2202", 16m) }),
            ("SOUTH", 9, new[] { ("SKU-4411", 20m), ("SKU-4105", 30m) }),
        })
            await Dispatch(await Confirmed(So(warehouse, days, lines)), warehouse, 0.5m);
        // Fully dispatched x4 (the last had a dispatch reversed and sent again)
        foreach (var (warehouse, days, lines) in new[]
        {
            ("MAIN", 20, new[] { ("SKU-1001", 200m), ("SKU-1188", 200m), ("SKU-1210", 200m) }),
            ("SOUTH", 17, new[] { ("SKU-3310", 10m), ("SKU-2040", 30m) }),
            ("MAIN", 14, new[] { ("SKU-5002", 40m), ("SKU-5310", 25.5m) }),
        })
            await Dispatch(await Confirmed(So(warehouse, days, lines)), warehouse, 1m);
        var redo = await Confirmed(So("MAIN", 12, ("SKU-4410", 15), ("SKU-4520", 25)));
        var wrong = await Dispatch(redo, "MAIN", 1m);
        await DspAs(Inventory, s => s.ReverseAsync(wrong.SalesDispatchId, "Picked from the wrong bin; goods returned to stock before leaving.", wrong.RowVersion, Guid.NewGuid(), ct));
        await Dispatch(redo, "MAIN", 1m);
        // Closed x2 (partially dispatched, remainder short-closed)
        foreach (var (warehouse, days, lines) in new[]
        {
            ("MAIN", 28, new[] { ("SKU-1005", 300m), ("SKU-1212", 200m) }),
            ("SOUTH", 25, new[] { ("SKU-3313", 6m), ("SKU-2203", 6m) }),
        })
        {
            var so = await Confirmed(So(warehouse, days, lines));
            await Dispatch(so, warehouse, 0.5m);
            var current = await SoAs(Sales, s => s.GetAsync(so.SalesOrderId, ct));
            await SoAs(Sales, s => s.CloseAsync(so.SalesOrderId, "Customer no longer needs the balance.", current.RowVersion, ct));
        }
        // Cancelled x2 (a draft, and a confirmed order whose reservation is released)
        var cancelDraft = await Create(So("MAIN", 10, ("SKU-1213", 5)));
        await SoAs(Sales, s => s.CancelAsync(cancelDraft.SalesOrderId, "Customer ordered through a distributor instead.", cancelDraft.RowVersion, ct));
        var cancelConfirmed = await Confirmed(So("SOUTH", 11, ("SKU-4106", 25)));
        await SoAs(Sales, s => s.CancelAsync(cancelConfirmed.SalesOrderId, "Project postponed to next quarter.", cancelConfirmed.RowVersion, ct));
    }

    // ------------------------------------------------------------------ acting as a user

    private Task<PurchaseOrderDto> PoAs(string user, Func<IPurchaseOrderService, Task<PurchaseOrderDto>> call) => As(user, call);
    private Task<GoodsReceiptDto> GrnAs(string user, Func<IGoodsReceiptService, Task<GoodsReceiptDto>> call) => As(user, call);
    private Task<SalesOrderDto> SoAs(string user, Func<ISalesOrderService, Task<SalesOrderDto>> call) => As(user, call);
    private Task<SalesDispatchDto> DspAs(string user, Func<ISalesDispatchService, Task<SalesDispatchDto>> call) => As(user, call);
    private Task<TransferDto> TrfAs(string user, Func<IStockTransferService, Task<TransferDto>> call) => As(user, call);
    private Task<AdjustmentDto> Adj(string user, Func<IStockAdjustmentService, Task<AdjustmentDto>> call) => As(user, call);

    /// <summary>
    /// Calls <typeparamref name="TService"/> as the demo user <paramref name="email"/>: a fresh scope whose principal is
    /// that user; the service resolves to an operation proxy, so the call runs in its own operation scope (own DbContext)
    /// with the principal copied over, exactly as a page call does.
    /// </summary>
    private async Task<T> As<TService, T>(string email, Func<TService, Task<T>> call) where TService : notnull
    {
        await using var scope = scopes.CreateAsyncScope();
        var principal = _principals.TryGetValue(email, out var cached) ? cached : _principals[email] = await PrincipalAsync(scope.ServiceProvider, email);
        scope.ServiceProvider.GetRequiredService<IPrincipalAccessor>().Impersonate(principal);
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static async Task<ClaimsPrincipal> PrincipalAsync(IServiceProvider services, string email)
    {
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(email) ?? throw new InvalidOperationException($"Demo user {email} is missing; run the demo user seed first.");
        return await services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user);
    }
}
