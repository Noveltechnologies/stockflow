using StockFlow.Application.Lookups;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Domain.Calculations;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Sales;

namespace StockFlow.Web.Mocks;

/// <summary>
/// Sample documents (UI-R6): 20 purchase orders and 20 sales orders covering every status, with their goods receipts
/// and dispatches (posted, draft, reversed). The mockups' documents are included: PO-2026-00131 (draft, S-30),
/// PO-2026-00127 (Partially Received with GRN-2026-00402 and -00411, S-31) and SO-2026-00244 (draft with a short
/// line at North Depot, S-35). Dates are relative to today.
/// </summary>
public sealed partial class OrdersMockStore
{
    public const decimal SeedApprovalThreshold = 5000m;

    private static readonly Guid MarcusId = MockUsers.IdFor(MockUsers.Marcus);
    private static readonly Guid PriyaId = MockUsers.IdFor(MockUsers.Priya);
    private static readonly Guid TomId = MockUsers.IdFor(MockUsers.Tom);
    private static readonly Guid LenaId = MockUsers.IdFor(MockUsers.Lena);
    private static readonly Guid AishaId = MockUsers.IdFor(MockUsers.Aisha);

    private sealed record L(string Sku, decimal Qty, decimal Price, decimal Disc = 0, decimal Tax = 15);

    private DateTime At(int daysAgo, int hour = 9, int minute = 0) =>
        Today.AddDays(-daysAgo).ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Utc);

    private void Seed()
    {
        var main = Catalog.Main;
        var north = Catalog.North;
        var south = Catalog.South;
        const string northline = "Northline Fasteners Ltd";

        // ---------- Purchase orders ----------
        var po112 = Po(112, northline, main, 34, -27, [new("SKU-1001", 8000, 0.40m), new("SKU-1188", 10000, 0.14m), new("SKU-1210", 12000, 0.05m)], "NF-Q-7710");
        Approve(Submit(po112, 34), 33);
        Receive(po112, 380, 30, TomId, [("SKU-1001", 8000), ("SKU-1188", 10000), ("SKU-1210", 12000)], note: "DN-55120");

        var po113 = Po(113, "Summit Safety Wear", north, 30, -24, [new("SKU-4410", 200, 6.75m), new("SKU-4105", 600, 3.10m)]);
        Submit(po113, 30);
        Receive(po113, 384, 26, LenaId, [("SKU-4410", 200)], note: "SSW-8812");
        Receive(po113, 390, 24, LenaId, [("SKU-4105", 600)], note: "SSW-8840");

        var po114 = Po(114, "Riverside Tools & Supply", main, 28, -21, [new("SKU-1305", 300, 1.85m)]);
        po114.Cancel(MarcusId, At(27, 10), "Duplicate of PO-2026-00115.");
        Touch(po114);

        var po115 = Po(115, "Riverside Tools & Supply", main, 27, -20, [new("SKU-1305", 300, 1.85m), new("SKU-1420", 120, 4.60m)]);
        Submit(po115, 27);
        Receive(po115, 389, 24, TomId, [("SKU-1305", 300), ("SKU-1420", 120)]);

        var po116 = Po(116, "Summit Safety Wear", main, 25, -18, [new("SKU-4410", 400, 6.75m), new("SKU-4220", 500, 2.10m)]);
        Submit(po116, 25);
        Receive(po116, 393, 20, TomId, [("SKU-4410", 250), ("SKU-4220", 500)]);
        po116.Close(PriyaId, At(16, 15), "Supplier discontinued the XL vest; the remaining 150 were cancelled with the supplier.");
        Touch(po116);

        var po117 = Po(117, "Polar Films Ltd", south, 22, -15, [new("SKU-2105", 300, 9.80m), new("SKU-3120", 100, 12.40m)]);
        Submit(po117, 22);
        Receive(po117, 395, 17, PriyaId, [("SKU-2105", 300), ("SKU-3120", 100)], note: "PF-30117");

        var po118 = Po(118, "Meridian Packaging", north, 20, -10, [new("SKU-2310", 2000, 0.95m)]);
        Submit(po118, 20);
        po118.Cancel(MarcusId, At(19, 11), "Customer project postponed; supplier informed.");
        Touch(po118);

        var po119 = Po(119, "Delta Industrial Lubricants", north, 18, -11, [new("SKU-5002", 300, 5.40m), new("SKU-5310", 200, 3.90m)]);
        Submit(po119, 18);
        Receive(po119, 398, 14, LenaId, [("SKU-5002", 300), ("SKU-5310", 200)]);

        var po120 = Po(120, "Cablecraft Electrical", main, 16, -9, [new("SKU-6010", 2500, 0.62m), new("SKU-6120", 1000, 0.48m), new("SKU-2201", 20000, 0.055m)]);
        Submit(po120, 16);
        Receive(po120, 399, 12, TomId, [("SKU-6010", 2500)], note: "CC-11982");
        Receive(po120, 400, 10, TomId, [("SKU-6120", 1000)], note: "CC-12007",
            reversed: (PriyaId, 9, "Delivered to the wrong warehouse; the supplier collected the cartons."));

        var po121 = Po(121, northline, north, 15, -8, [new("SKU-1001", 5000, 0.40m), new("SKU-1188", 6000, 0.14m)]);
        Submit(po121, 15);
        Receive(po121, 405, 10, LenaId, [("SKU-1001", 5000), ("SKU-1188", 6000)], note: "DN-55488");

        var po122 = Po(122, "Delta Industrial Lubricants", south, 12, -2, [new("SKU-5002", 240, 5.40m), new("SKU-5310", 240, 3.90m)]);
        Submit(po122, 12);
        Receive(po122, 408, 7, PriyaId, [("SKU-5002", 120)], note: "DIL-4471");
        Receive(po122, 419, 0, PriyaId, [("SKU-5310", 240)], note: "DIL-4519", draft: true);

        var po123 = Po(123, "Ironclad Hardware", north, 9, 5, [new("SKU-1305", 1500, 1.85m), new("SKU-1420", 600, 4.60m)], "IH-2026-311");
        Approve(Submit(po123, 9), 8);

        var po124 = Po(124, "Meridian Packaging", main, 8, 6, [new("SKU-2310", 1500, 0.95m), new("SKU-2040", 300, 2.80m)]);
        Submit(po124, 8);

        var po125 = Po(125, northline, main, 7, 10, [new("SKU-1001", 12000, 0.42m), new("SKU-1188", 8000, 0.15m)], "NF-Q-7902");
        Submit(po125, 7);
        po125.Reject(PriyaId, At(6, 14, 5), "Prices are above the 2026 framework agreement. Ask Northline to re-quote at contract rates.");
        Rejections[po125.PurchaseOrderId] = (PriyaId, At(6, 14, 5));
        Touch(po125);

        Po(126, "SafeGuard PPE Co.", south, 6, 8, [new("SKU-4105", 1200, 3.10m), new("SKU-4220", 800, 2.10m), new("SKU-4630", 3000, 0.18m)], "SG-55031")
            .Pipe(p => Submit(p, 6));

        // S-31 mockup: PO-2026-00127, Pack-Right Supplies, Partially Received.
        var po127 = Po(127, "Pack-Right Supplies", main, 12, 5,
            [new("SKU-2040", 1200, 2.80m), new("SKU-3310", 120, 18.00m), new("SKU-2201", 10000, 0.055m), new("SKU-4105", 150, 3.10m)], "PR-20931");
        Approve(Submit(po127, 12), 12, 11);
        Receive(po127, 402, 6, TomId, [("SKU-2040", 800), ("SKU-3310", 120)], note: "PR-DN-4410");
        Receive(po127, 411, 3, TomId, [("SKU-2201", 6000)], note: "PR-DN-4488");

        Po(128, "Cablecraft Electrical", main, 4, 10, [new("SKU-6010", 6000, 0.62m), new("SKU-6120", 3000, 0.48m), new("SKU-2201", 15000, 0.055m)])
            .Pipe(p => Submit(p, 4));
        Po(129, northline, north, 3, 11, [new("SKU-1001", 10000, 0.40m), new("SKU-1210", 20000, 0.05m), new("SKU-1188", 4000, 0.14m)], "NF-Q-8015")
            .Pipe(p => Submit(p, 3));
        Po(130, "Polar Films Ltd", north, 1, 14, [new("SKU-2105", 200, 9.80m), new("SKU-3120", 40, 12.40m)]);

        // S-30 mockup: PO-2026-00131, Northline Fasteners, Draft (approved automatically on submit: 4,915.33 ≤ 5,000).
        var po131 = Po(131, northline, main, 0, 7,
            [new("SKU-1188", 5000, 0.14m), new("SKU-1001", 4000, 0.40m, 5), new("SKU-1210", 6000, 0.05m), new("SKU-3310", 100, 17.90m, 2)], "Q-88213");
        po131.CreatedAt = At(0, 8, 40);

        SetSequence("PO", 131);
        SetSequence("GRN", 419);

        // ---------- Sales orders ----------
        var so225 = So(225, "Kestrel Engineering", main, 30, -25, [new("SKU-1001", 2000, 0.75m), new("SKU-1188", 2000, 0.29m)], "KE-7781");
        Confirm(so225, 30);
        Dispatch(so225, 690, 27, TomId, [("SKU-1001", 2000), ("SKU-1188", 2000)], "UPS 1Z884A");

        var so226 = So(226, "Brightside Construction", south, 28, -22, [new("SKU-4105", 100, 5.90m), new("SKU-4410", 30, 12.50m)], "BC-2209");
        Confirm(so226, 28);
        Dispatch(so226, 694, 25, PriyaId, [("SKU-4105", 100), ("SKU-4410", 30)], "Own van");

        var so227 = So(227, "Northgate Retail Group", main, 27, -20, [new("SKU-2040", 120, 4.20m)], "NRG-55012");
        so227.Cancel(AishaId, At(27, 12), "Customer placed the order twice; kept SO-2026-00228.");
        Touch(so227);

        var so228 = So(228, "Northgate Retail Group", main, 27, -20, [new("SKU-2040", 120, 4.20m), new("SKU-2310", 500, 1.80m)], "NRG-55012");
        Confirm(so228, 27);
        Dispatch(so228, 697, 24, TomId, [("SKU-2040", 120), ("SKU-2310", 300)], "DHL 7781 2231");
        Dispatch(so228, 702, 21, TomId, [("SKU-2310", 200)], "DHL 7781 2290");

        var so229 = So(229, "Oakridge Manufacturing", main, 25, -18, [new("SKU-1305", 200, 3.20m), new("SKU-1420", 80, 7.90m)], "OM-1180");
        Confirm(so229, 25);
        Dispatch(so229, 704, 22, TomId, [("SKU-1305", 200), ("SKU-1420", 50)]);
        so229.Close(AishaId, At(19, 16), "Customer cancelled the remaining 30 boxes.");
        foreach (var i in so229.Items) i.QuantityReserved = 0;
        Touch(so229);

        var so230 = So(230, "Harbour Logistics Ltd", north, 22, -16, [new("SKU-3310", 20, 26.50m), new("SKU-2105", 40, 15.50m)], "HL-PO-5390");
        Confirm(so230, 22);
        Dispatch(so230, 705, 20, LenaId, [("SKU-3310", 20), ("SKU-2105", 40)], "Harbour own collection");

        var so231 = So(231, "Quayside Marine Services", main, 18, -12, [new("SKU-5002", 60, 8.90m), new("SKU-5310", 40, 6.80m), new("SKU-4220", 50, 4.50m)], "QMS-0442");
        Confirm(so231, 18);
        Dispatch(so231, 710, 15, TomId, [("SKU-5002", 60)], "UPS 1Z90B1");
        Dispatch(so231, 712, 14, TomId, [("SKU-5310", 40)], "UPS 1Z90B7", reversed: (PriyaId, 13, "Wrong items picked; goods returned to stock."));

        var so232 = So(232, "Pinecrest Builders", south, 16, -9, [new("SKU-4220", 60, 4.50m), new("SKU-4630", 500, 0.45m)], "PB-310");
        Confirm(so232, 16);
        so232.Cancel(AishaId, At(15, 10), "Project on hold until January.");
        foreach (var i in so232.Items) i.QuantityReserved = 0;
        Touch(so232);

        var so233 = So(233, "Redwood Distribution", north, 14, -6, [new("SKU-2040", 300, 4.20m), new("SKU-1001", 500, 0.75m)], "RD-88120");
        Confirm(so233, 14);
        Dispatch(so233, 715, 10, LenaId, [("SKU-2040", 200), ("SKU-1001", 400)], "XPO 55-1209");

        var so234 = So(234, "Vantage Warehousing", south, 13, -8, [new("SKU-2310", 300, 1.80m), new("SKU-3120", 20, 19.90m)]);
        Confirm(so234, 13);
        Dispatch(so234, 717, 10, PriyaId, [("SKU-2310", 300), ("SKU-3120", 20)]);

        var so235 = So(235, "Silverline Fit-Out", main, 11, -4, [new("SKU-6010", 800, 1.10m), new("SKU-6120", 200, 1.10m)], "SFO-7731");
        Confirm(so235, 11);
        Dispatch(so235, 720, 8, TomId, [("SKU-6010", 450.5m)], "Own van");
        Dispatch(so235, 744, 0, TomId, [("SKU-6120", 100)], "Own van", draft: true);

        var so236 = So(236, "Thornbury Automotive", main, 9, 2, [new("SKU-5002", 24, 8.90m), new("SKU-5310", 36, 6.80m)], "TA-2026-118");
        Confirm(so236, 9);

        var so237 = So(237, "Westfield Property Services", south, 8, 1, [new("SKU-4630", 1000, 0.45m), new("SKU-4220", 100, 4.50m)], "WPS-4412");
        Confirm(so237, 8);
        Dispatch(so237, 725, 5, PriyaId, [("SKU-4630", 600)]);

        // Reserves at North Depot so the S-35 mockup shows 980 / 2,080 / 132 available.
        var so238 = So(238, "Harbour Logistics Ltd", north, 7, 3, [new("SKU-2040", 40, 4.20m), new("SKU-1001", 100, 0.75m), new("SKU-5002", 12, 8.90m)], "HL-PO-5488");
        Confirm(so238, 7);

        Confirm(So(239, "Lakeside Facilities Management", south, 6, 4, [new("SKU-1188", 500, 0.29m), new("SKU-4105", 40, 5.90m)], "LFM-209"), 6);
        Confirm(So(240, "Yardley Electrical Contractors", main, 5, 5, [new("SKU-6010", 1200, 1.10m), new("SKU-6120", 300, 1.10m), new("SKU-2201", 2000, 0.12m)], "YEC-3302"), 5);
        Confirm(So(241, "Upland Farm Supplies", south, 4, 6, [new("SKU-4410", 10, 12.50m), new("SKU-4105", 20, 5.90m)]), 4);
        So(242, "Kestrel Engineering", main, 2, 9, [new("SKU-1210", 3000, 0.12m), new("SKU-1001", 3000, 0.75m, 2.5m)], "KE-7902");
        So(243, "Oakridge Manufacturing", south, 1, 10, [new("SKU-3310", 12, 26.50m)], "OM-1244");
        // S-35 mockup: SO-2026-00244, Harbour Logistics, North Depot, SKU-5002 short (150 > 132 available).
        var so244 = So(244, "Harbour Logistics Ltd", north, 0, 3, [new("SKU-2040", 300, 4.20m), new("SKU-1001", 1500, 0.75m, 5), new("SKU-5002", 150, 8.90m)], "HL-PO-5521");
        so244.CreatedAt = At(0, 9, 20);

        SetSequence("SO", 244);
        SetSequence("DSP", 744);

        // ---------- Stock on hand (reserved comes from the confirmed orders above) ----------
        foreach (var p in MockCatalog.Products.Where(p => p.IsActive))
            foreach (var w in new[] { main, north, south })
                OnHand[(p.Id, w.WarehouseId)] = 120 + (p.Id % 7) * 85 + w.WarehouseId * 10;
        void Set(string sku, WarehouseRefDto w, decimal qty) => OnHand[(MockCatalog.ProductBySku(sku).Id, w.WarehouseId)] = qty;
        Set("SKU-1001", main, 4200); Set("SKU-1001", north, 2280); Set("SKU-1188", south, 2140); Set("SKU-2040", north, 1120);
        Set("SKU-2201", main, 4350); Set("SKU-3310", main, 38); Set("SKU-4105", main, 460); Set("SKU-4410", south, 22);
        Set("SKU-5002", north, 144); Set("SKU-5002", main, 90); Set("SKU-5310", main, 150); Set("SKU-6010", main, 3200.5m);
        Set("SKU-6120", main, 900); Set("SKU-4220", main, 300); Set("SKU-4105", south, 180); Set("SKU-4630", south, 2500);
        Set("SKU-4220", south, 260); Set("SKU-2201", main, 4350);
    }

    // ---------- seed helpers ----------

    private PurchaseOrder Po(int seq, string supplier, WarehouseRefDto warehouse, int daysAgo, int? expectedInDays, IReadOnlyList<L> lines, string? reference = null)
    {
        var po = new PurchaseOrder
        {
            PurchaseOrderId = seq,
            PoNumber = $"PO-{Today.Year}-{seq:00000}",
            SupplierId = MockCatalog.SupplierNamed(supplier).Id,
            WarehouseId = warehouse.WarehouseId,
            OrderDate = Today.AddDays(-daysAgo),
            ExpectedDate = expectedInDays is { } e ? Today.AddDays(e) : null,
            SupplierReference = reference,
            CreatedAt = At(daysAgo, 8, 30),
            CreatedBy = MarcusId,
        };
        short n = 0;
        foreach (var l in lines)
            po.Items.Add(new PurchaseOrderItem
            {
                PurchaseOrderItemId = NextId(), PurchaseOrderId = seq, LineNumber = ++n, ProductId = MockCatalog.ProductBySku(l.Sku).Id,
                QuantityOrdered = l.Qty, UnitPrice = l.Price, DiscountPercent = l.Disc, TaxRatePercent = l.Tax,
            });
        po.RecalculateTotals();
        Touch(po);
        PurchaseOrders.Add(po);
        return po;
    }

    private PurchaseOrder Submit(PurchaseOrder po, int daysAgo)
    {
        po.Submit(MarcusId, At(daysAgo, 9, 12), SeedApprovalThreshold);
        Touch(po);
        return po;
    }

    private void Approve(PurchaseOrder po, int daysAgo, int hour = 11)
    {
        po.Approve(PriyaId, At(daysAgo, hour, 40));
        Touch(po);
    }

    private void Receive(PurchaseOrder po, int grn, int daysAgo, Guid by, IReadOnlyList<(string Sku, decimal Qty)> lines,
        string? note = null, bool draft = false, (Guid By, int DaysAgo, string Reason)? reversed = null)
    {
        var receipt = new GoodsReceipt
        {
            GoodsReceiptId = grn,
            GrnNumber = $"GRN-{Today.Year}-{grn:00000}",
            PurchaseOrderId = po.PurchaseOrderId,
            WarehouseId = po.WarehouseId,
            SupplierDeliveryNote = note,
            CreatedAt = At(daysAgo, 9, 5),
            CreatedBy = by,
        };
        foreach (var (sku, qty) in lines)
        {
            var item = po.Items.Single(i => i.ProductId == MockCatalog.ProductBySku(sku).Id);
            receipt.Items.Add(new GoodsReceiptItem
            {
                GoodsReceiptItemId = NextId(), GoodsReceiptId = grn, PurchaseOrderItemId = item.PurchaseOrderItemId,
                ProductId = item.ProductId, QuantityReceived = qty, UnitCost = item.NetUnitPrice,
            });
        }
        Receipts.Add(receipt);
        if (draft)
        {
            Touch(receipt);
            return;
        }
        receipt.MarkPosted(by, At(daysAgo, 9, 42));
        ReceiptPostings[grn] = 90000 + grn;
        ApplyReceipt(po, receipt, +1);
        if (reversed is { } r)
        {
            receipt.MarkReversed(r.By, At(r.DaysAgo, 14), r.Reason);
            ApplyReceipt(po, receipt, -1);
        }
        Touch(receipt);
        Touch(po);
    }

    /// <summary>Adds (sign +1) or removes (−1) a receipt's quantities on its PO and recalculates the PO status.</summary>
    public static void ApplyReceipt(PurchaseOrder po, GoodsReceipt receipt, int sign)
    {
        foreach (var gi in receipt.Items)
            po.Items.Single(i => i.PurchaseOrderItemId == gi.PurchaseOrderItemId).QuantityReceived += sign * gi.QuantityReceived;
        po.RecalculateReceiptStatus();
    }

    private SalesOrder So(int seq, string customer, WarehouseRefDto warehouse, int daysAgo, int? requestedInDays, IReadOnlyList<L> lines, string? reference = null)
    {
        var c = MockCatalog.CustomerNamed(customer);
        var a = c.Address ?? new ShippingAddressDto();
        var so = new SalesOrder
        {
            SalesOrderId = seq,
            SoNumber = $"SO-{Today.Year}-{seq:00000}",
            CustomerId = c.Id,
            WarehouseId = warehouse.WarehouseId,
            OrderDate = Today.AddDays(-daysAgo),
            RequestedDate = requestedInDays is { } r ? Today.AddDays(r) : null,
            CustomerReference = reference,
            ShipAddressLine1 = a.AddressLine1, ShipAddressLine2 = a.AddressLine2, ShipCity = a.City, ShipRegion = a.Region,
            ShipPostalCode = a.PostalCode, ShipCountry = a.Country,
            CreatedAt = At(daysAgo, 10, 15),
            CreatedBy = AishaId,
        };
        short n = 0;
        foreach (var l in lines)
            so.Items.Add(new SalesOrderItem
            {
                SalesOrderItemId = NextId(), SalesOrderId = seq, LineNumber = ++n, ProductId = MockCatalog.ProductBySku(l.Sku).Id,
                QuantityOrdered = l.Qty, UnitPrice = l.Price, DiscountPercent = l.Disc, TaxRatePercent = l.Tax,
            });
        so.RecalculateTotals();
        Touch(so);
        SalesOrders.Add(so);
        return so;
    }

    private void Confirm(SalesOrder so, int daysAgo)
    {
        so.Confirm(AishaId, At(daysAgo, 11, 30));
        foreach (var i in so.Items) i.QuantityReserved = i.QuantityOrdered;
        Touch(so);
    }

    private void Dispatch(SalesOrder so, int dsp, int daysAgo, Guid by, IReadOnlyList<(string Sku, decimal Qty)> lines, string? carrier = null,
        bool draft = false, (Guid By, int DaysAgo, string Reason)? reversed = null)
    {
        var dispatch = new SalesDispatch
        {
            SalesDispatchId = dsp,
            DispatchNumber = $"DSP-{Today.Year}-{dsp:00000}",
            SalesOrderId = so.SalesOrderId,
            WarehouseId = so.WarehouseId,
            CarrierReference = carrier,
            CreatedAt = At(daysAgo, 8, 50),
            CreatedBy = by,
        };
        foreach (var (sku, qty) in lines)
        {
            var item = so.Items.Single(i => i.ProductId == MockCatalog.ProductBySku(sku).Id);
            dispatch.Items.Add(new SalesDispatchItem
            {
                SalesDispatchItemId = NextId(), SalesDispatchId = dsp, SalesOrderItemId = item.SalesOrderItemId, ProductId = item.ProductId,
                QuantityDispatched = qty, UnitCost = 0,
            });
        }
        Dispatches.Add(dispatch);
        if (draft)
        {
            Touch(dispatch);
            return;
        }
        foreach (var di in dispatch.Items) di.UnitCost = AverageCost(di.ProductId);
        dispatch.MarkPosted(by, At(daysAgo, 9, 15));
        DispatchPostings[dsp] = 95000 + dsp;
        ApplyDispatch(so, dispatch, +1);
        if (reversed is { } r)
        {
            dispatch.MarkReversed(r.By, At(r.DaysAgo, 15), r.Reason);
            ApplyDispatch(so, dispatch, -1);
        }
        Touch(dispatch);
        Touch(so);
    }

    /// <summary>Posts (+1) or reverses (−1) a dispatch on its SO lines: reserved ↔ dispatched; recalculates the SO status.</summary>
    public static void ApplyDispatch(SalesOrder so, SalesDispatch dispatch, int sign)
    {
        foreach (var di in dispatch.Items)
        {
            var item = so.Items.Single(i => i.SalesOrderItemId == di.SalesOrderItemId);
            item.QuantityDispatched += sign * di.QuantityDispatched;
            item.QuantityReserved -= sign * di.QuantityDispatched;
        }
        so.RecalculateDispatchStatus();
    }

    /// <summary>Sample moving average cost: the default purchase price (4 decimals).</summary>
    public decimal AverageCost(int productId) => TotalsCalculator.RoundPrice(ProductInfo(productId).PurchasePrice);
}

internal static class MockSeedExtensions
{
    public static T Pipe<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
