using StockFlow.Domain.Enums;

namespace StockFlow.Web.Mocks.StockDocs;

/// <summary>
/// Sample data (UI-R6): 12 adjustments and 12 transfers covering every status, warehouses Main Warehouse / North
/// Depot / South Depot and the SKUs of the screen designs. People are the demo users (Tom Okafor = warehouse,
/// Lena Brandt = warehouse2, Priya Nair = inventory) plus Sam Ortiz, a second inventory manager who is not a
/// demo login, so every self-approval rule can be seen.
/// </summary>
public static class MockStockDocsSampleData
{
    public static readonly MockUser Tom = new("warehouse@stockflow.local", "Tom Okafor");
    public static readonly MockUser Lena = new("warehouse2@stockflow.local", "Lena Brandt");
    public static readonly MockUser Priya = new("inventory@stockflow.local", "Priya Nair");
    public static readonly MockUser Sam = new("sam.ortiz@stockflow.local", "Sam Ortiz");

    public const int BoltM8 = 9101, HexNutM8 = 9102, PackingTape = 9103, PalletWrap = 9104, Gloves = 9105,
        HiVisVest = 9106, Lubricant = 9107, CableTies = 9108, HydraulicOil = 9109, LabelRibbon = 9110;

    /// <summary>Sample dates are relative to today: day 14 = yesterday, day 1 = two weeks before (so nothing lies in the future).</summary>
    private static DateTime D(int day, int hour, int minute) =>
        DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(day - 15).AddHours(hour).AddMinutes(minute), DateTimeKind.Utc);

    public static void Fill(MockStockDocsStore s)
    {
        s.Products.AddRange(
        [
            new() { Id = BoltM8, Sku = "SKU-1001", Name = "Steel bolt M8", Unit = "PCS", AverageCost = 0.12m },
            new() { Id = HexNutM8, Sku = "SKU-1188", Name = "Hex nut M8", Unit = "PCS", AverageCost = 0.15m },
            new() { Id = PackingTape, Sku = "SKU-2040", Name = "Packing tape 48 mm", Unit = "ROLL", AverageCost = 2.85m },
            new() { Id = PalletWrap, Sku = "SKU-3310", Name = "Pallet wrap 500 mm", Unit = "ROLL", AverageCost = 18.40m },
            new() { Id = Gloves, Sku = "SKU-4105", Name = "Safety gloves, size L", Unit = "PAIR", AverageCost = 3.20m },
            new() { Id = HiVisVest, Sku = "SKU-4410", Name = "Hi-vis vest, size XL", Unit = "PCS", AverageCost = 6.75m },
            new() { Id = Lubricant, Sku = "SKU-5002", Name = "Lubricant spray 400 ml", Unit = "CAN", AverageCost = 5.40m },
            new() { Id = CableTies, Sku = "SKU-6120", Name = "Cable ties 200 mm", Unit = "PACK", AverageCost = null },
            new() { Id = HydraulicOil, Sku = "SKU-8050", Name = "Hydraulic oil ISO 46", Unit = "L", AllowsDecimal = true, AverageCost = 4.10m },
            new() { Id = LabelRibbon, Sku = "SKU-7300", Name = "Label printer ribbon", Unit = "ROLL", AverageCost = null },
        ]);

        void B(string wh, int product, decimal onHand, decimal reserved = 0) =>
            s.Balances[(wh, product)] = new MockBalance { OnHand = onHand, Reserved = reserved, HasTransactions = true };

        B("MAIN", BoltM8, 4760, 200); B("MAIN", HexNutM8, 3200); B("MAIN", PackingTape, 1450, 100); B("MAIN", PalletWrap, 260);
        B("MAIN", Gloves, 520); B("MAIN", HiVisVest, 64); B("MAIN", Lubricant, 90); B("MAIN", HydraulicOil, 380.5m);
        B("NORTH", BoltM8, 1200); B("NORTH", HexNutM8, 900); B("NORTH", PackingTape, 1120, 140); B("NORTH", PalletWrap, 85);
        B("NORTH", Gloves, 310); B("NORTH", Lubricant, 144, 12); B("NORTH", HydraulicOil, 120);
        B("SOUTH", BoltM8, 600); B("SOUTH", HexNutM8, 2140); B("SOUTH", PackingTape, 300); B("SOUTH", Gloves, 460, 50);
        B("SOUTH", HiVisVest, 22); B("SOUTH", Lubricant, 40);

        AddAdjustments(s);
        AddTransfers(s);
    }

    private static MockAdjustmentLine Counted(MockStockDocsStore s, int product, decimal counted, decimal? atSubmit = null, decimal? posted = null, decimal? unitCost = null) =>
        new() { Id = s.NextLineId(), ProductId = product, Mode = AdjustmentLineMode.Counted, CountedQuantity = counted, OnHandAtSubmit = atSubmit, PostedQuantityChange = posted, UnitCost = unitCost };

    private static MockAdjustmentLine Change(MockStockDocsStore s, int product, decimal change, decimal? atSubmit = null, decimal? posted = null, decimal? unitCost = null) =>
        new() { Id = s.NextLineId(), ProductId = product, Mode = AdjustmentLineMode.Change, QuantityChange = change, OnHandAtSubmit = atSubmit, PostedQuantityChange = posted, UnitCost = unitCost };

    private static void AddAdjustments(MockStockDocsStore s)
    {
        var a = s.Adjustments;
        a.Add(new MockAdjustment
        {
            Id = 89, Number = "ADJ-2026-00089", Warehouse = "MAIN", Reason = AdjustmentReason.Found, Status = AdjustmentStatus.Submitted,
            Notes = "Two cartons found behind racking in aisle F.", CreatedAt = D(11, 8, 15), CreatedBy = Tom, SubmittedAt = D(11, 8, 20), SubmittedBy = Tom,
            Lines = [Change(s, Gloves, 400, atSubmit: 520)],
        });
        a.Add(new MockAdjustment
        {
            Id = 90, Number = "ADJ-2026-00090", Warehouse = "MAIN", Reason = AdjustmentReason.OpeningStock, Status = AdjustmentStatus.Posted,
            Notes = "Go-live opening balance.", CreatedAt = D(1, 7, 0), CreatedBy = Priya, SubmittedAt = D(1, 7, 5), SubmittedBy = Priya, PostedAt = D(1, 7, 5),
            Lines = [Change(s, BoltM8, 5000, atSubmit: 0, posted: 5000, unitCost: 0.12m)],
        });
        a.Add(new MockAdjustment
        {
            Id = 91, Number = "ADJ-2026-00091", Warehouse = "NORTH", Reason = AdjustmentReason.Found, Status = AdjustmentStatus.Posted,
            CreatedAt = D(3, 10, 12), CreatedBy = Lena, SubmittedAt = D(3, 10, 14), SubmittedBy = Lena, PostedAt = D(3, 10, 14),
            Lines = [Change(s, Lubricant, 12, atSubmit: 132, posted: 12, unitCost: 5.40m)],
        });
        a.Add(new MockAdjustment
        {
            Id = 92, Number = "ADJ-2026-00092", Warehouse = "MAIN", Reason = AdjustmentReason.Damaged, Status = AdjustmentStatus.Posted,
            Notes = "Vests torn during unloading.", CreatedAt = D(4, 9, 0), CreatedBy = Tom, SubmittedAt = D(4, 9, 3), SubmittedBy = Tom,
            ApprovedAt = D(4, 11, 30), ApprovedBy = Priya, PostedAt = D(4, 11, 30),
            Lines = [Change(s, HiVisVest, -6, atSubmit: 70, posted: -6, unitCost: 6.75m)],
        });
        a.Add(new MockAdjustment
        {
            Id = 93, Number = "ADJ-2026-00093", Warehouse = "NORTH", Reason = AdjustmentReason.CountCorrection, Status = AdjustmentStatus.Reversed,
            CreatedAt = D(5, 14, 0), CreatedBy = Lena, SubmittedAt = D(5, 14, 10), SubmittedBy = Lena, ApprovedAt = D(5, 15, 0), ApprovedBy = Priya,
            PostedAt = D(5, 15, 0), ReversedAt = D(6, 9, 45), ReversedBy = Sam, ReverseReason = "Count entered against the wrong bin.",
            Lines = [Counted(s, PalletWrap, 80, atSubmit: 85, posted: -5, unitCost: 18.40m)],
        });
        a.Add(new MockAdjustment
        {
            Id = 94, Number = "ADJ-2026-00094", Warehouse = "MAIN", Reason = AdjustmentReason.Expired, Status = AdjustmentStatus.Cancelled,
            CreatedAt = D(7, 8, 30), CreatedBy = Tom, CancelledAt = D(7, 9, 0), CancelledBy = Tom,
            Lines = [Change(s, Lubricant, -10)],
        });
        a.Add(new MockAdjustment
        {
            Id = 95, Number = "ADJ-2026-00095", Warehouse = "MAIN", Reason = AdjustmentReason.CountCorrection, Status = AdjustmentStatus.Submitted,
            Notes = "Monthly cycle count, aisle A.", CreatedAt = D(10, 16, 0), CreatedBy = Tom, SubmittedAt = D(10, 16, 20), SubmittedBy = Tom,
            // On hand of SKU-1001 has moved since submit (4,800 → 4,760): approvers see the warning.
            Lines = [Counted(s, BoltM8, 4700, atSubmit: 4800), Counted(s, HexNutM8, 3180, atSubmit: 3200)],
        });
        a.Add(new MockAdjustment
        {
            Id = 96, Number = "ADJ-2026-00096", Warehouse = "NORTH", Reason = AdjustmentReason.LostOrStolen, Status = AdjustmentStatus.Submitted,
            Notes = "Rolls missing after weekend; security informed.", CreatedAt = D(12, 9, 5), CreatedBy = Lena, SubmittedAt = D(12, 9, 6), SubmittedBy = Lena,
            Lines = [Change(s, PalletWrap, -4, atSubmit: 85)],
        });
        a.Add(new MockAdjustment
        {
            Id = 97, Number = "ADJ-2026-00097", Warehouse = "SOUTH", Reason = AdjustmentReason.Other, Status = AdjustmentStatus.Submitted,
            Notes = "Pallet of gloves found mislabelled as size M; relabelled and moved.", CreatedAt = D(12, 13, 40), CreatedBy = Priya,
            SubmittedAt = D(12, 13, 45), SubmittedBy = Priya,
            Lines = [Change(s, Gloves, -20, atSubmit: 460)],
        });
        a.Add(new MockAdjustment
        {
            Id = 98, Number = "ADJ-2026-00098", Warehouse = "SOUTH", Reason = AdjustmentReason.CountCorrection, Status = AdjustmentStatus.Draft,
            Notes = "Cycle count of aisle C, bins C04–C09.", CreatedAt = D(13, 15, 10), CreatedBy = Priya,
            Lines = [Counted(s, HexNutM8, 2100), Counted(s, HiVisVest, 24)],
        });
        a.Add(new MockAdjustment
        {
            Id = 99, Number = "ADJ-2026-00099", Warehouse = "MAIN", Reason = AdjustmentReason.Damaged, Status = AdjustmentStatus.Draft,
            Notes = "Water damage near dock door 2.", CreatedAt = D(11, 10, 0), CreatedBy = Tom, SubmittedAt = D(11, 10, 2), SubmittedBy = Tom,
            RejectedReason = "Attach the damage photos and recount the vests.", RejectedBy = Priya, RejectedAt = D(12, 8, 30),
            Lines = [Change(s, HiVisVest, -3)],
        });
        a.Add(new MockAdjustment
        {
            Id = 100, Number = "ADJ-2026-00100", Warehouse = "MAIN", Reason = AdjustmentReason.Found, Status = AdjustmentStatus.Draft,
            Notes = "New cable ties delivered without a PO; supplier invoice to follow.", CreatedAt = D(14, 7, 50), CreatedBy = Tom,
            Lines = [Change(s, CableTies, 50, unitCost: 0.80m)],
        });
    }

    private static MockTransferLine L(MockStockDocsStore s, int product, decimal requested, decimal dispatched = 0, decimal received = 0,
        decimal? unitCost = null, string? varianceReason = null) =>
        new() { Id = s.NextLineId(), ProductId = product, QuantityRequested = requested, QuantityDispatched = dispatched, QuantityReceived = received, UnitCost = unitCost, VarianceReason = varianceReason };

    private static void AddTransfers(MockStockDocsStore s)
    {
        var t = s.Transfers;
        t.Add(new MockTransfer
        {
            Id = 45, Number = "TRF-2026-00045", Source = "MAIN", Destination = "NORTH", Status = TransferStatus.Received,
            CreatedAt = D(2, 9, 0), CreatedBy = Tom, SubmittedAt = D(2, 9, 5), SubmittedBy = Tom, ApprovedAt = D(2, 10, 0), ApprovedBy = Priya,
            DispatchedAt = D(3, 8, 0), DispatchedBy = Tom, ReceivedAt = D(3, 15, 20), ReceivedBy = Lena,
            Lines = [L(s, BoltM8, 1000, 1000, 1000, 0.12m), L(s, HexNutM8, 500, 500, 500, 0.15m)],
        });
        t.Add(new MockTransfer
        {
            Id = 46, Number = "TRF-2026-00046", Source = "NORTH", Destination = "SOUTH", Status = TransferStatus.Received,
            CreatedAt = D(3, 11, 0), CreatedBy = Lena, SubmittedAt = D(3, 11, 2), SubmittedBy = Lena, ApprovedAt = D(3, 13, 0), ApprovedBy = Priya,
            DispatchedAt = D(4, 8, 30), DispatchedBy = Lena, ReceivedAt = D(5, 10, 0), ReceivedBy = Priya,
            VarianceAcknowledgedAt = D(5, 14, 0), VarianceAcknowledgedBy = Sam,
            Lines = [L(s, Lubricant, 24, 24, 22, 5.40m, "Two cans dented and leaking; disposed.")],
        });
        t.Add(new MockTransfer
        {
            Id = 47, Number = "TRF-2026-00047", Source = "MAIN", Destination = "SOUTH", Status = TransferStatus.Cancelled,
            CreatedAt = D(5, 9, 0), CreatedBy = Tom, SubmittedAt = D(5, 9, 10), SubmittedBy = Tom, CancelledAt = D(5, 12, 0), CancelledBy = Tom,
            CancelReason = "South Depot received the gloves from the supplier directly.",
            Lines = [L(s, Gloves, 100)],
        });
        t.Add(new MockTransfer
        {
            Id = 48, Number = "TRF-2026-00048", Source = "MAIN", Destination = "NORTH", Status = TransferStatus.VarianceReview,
            CreatedAt = D(8, 9, 0), CreatedBy = Tom, SubmittedAt = D(8, 9, 5), SubmittedBy = Tom, ApprovedAt = D(8, 11, 0), ApprovedBy = Priya,
            DispatchedAt = D(9, 8, 0), DispatchedBy = Tom, ReceivedAt = D(9, 16, 0), ReceivedBy = Lena,
            Lines = [L(s, PackingTape, 200, 200, 196, 2.85m, "4 rolls crushed in transit"), L(s, PalletWrap, 20, 20, 20, 18.40m)],
        });
        t.Add(new MockTransfer
        {
            Id = 49, Number = "TRF-2026-00049", Source = "NORTH", Destination = "MAIN", Status = TransferStatus.InTransit,
            Notes = "Return of surplus oil after the North line refit.",
            CreatedAt = D(11, 9, 0), CreatedBy = Lena, SubmittedAt = D(11, 9, 3), SubmittedBy = Lena, ApprovedAt = D(11, 10, 30), ApprovedBy = Priya,
            DispatchedAt = D(12, 7, 45), DispatchedBy = Lena,
            Lines = [L(s, HydraulicOil, 60, 57.5m, 0, 4.10m)],
        });
        t.Add(new MockTransfer
        {
            Id = 50, Number = "TRF-2026-00050", Source = "MAIN", Destination = "NORTH", Status = TransferStatus.Approved,
            CreatedAt = D(12, 14, 0), CreatedBy = Tom, SubmittedAt = D(12, 14, 2), SubmittedBy = Tom, ApprovedAt = D(13, 9, 0), ApprovedBy = Priya,
            Lines = [L(s, Gloves, 120), L(s, HiVisVest, 80)],
        });
        t.Add(new MockTransfer
        {
            Id = 51, Number = "TRF-2026-00051", Source = "MAIN", Destination = "NORTH", Status = TransferStatus.InTransit,
            CreatedAt = D(10, 9, 10), CreatedBy = Tom, SubmittedAt = D(10, 9, 12), SubmittedBy = Tom, ApprovedAt = D(10, 11, 40), ApprovedBy = Priya,
            DispatchedAt = D(13, 8, 58), DispatchedBy = Tom,
            Lines = [L(s, PalletWrap, 40, 40, 0, 18.40m), L(s, PackingTape, 240, 200, 0, 2.85m)],
        });
        t.Add(new MockTransfer
        {
            Id = 52, Number = "TRF-2026-00052", Source = "MAIN", Destination = "SOUTH", Status = TransferStatus.Submitted,
            CreatedAt = D(13, 10, 0), CreatedBy = Tom, SubmittedAt = D(13, 10, 5), SubmittedBy = Tom,
            Lines = [L(s, BoltM8, 800), L(s, HexNutM8, 800)],
        });
        t.Add(new MockTransfer
        {
            Id = 53, Number = "TRF-2026-00053", Source = "NORTH", Destination = "MAIN", Status = TransferStatus.Submitted,
            CreatedAt = D(13, 15, 30), CreatedBy = Lena, SubmittedAt = D(13, 15, 31), SubmittedBy = Lena,
            Lines = [L(s, Lubricant, 30)],
        });
        t.Add(new MockTransfer
        {
            Id = 54, Number = "TRF-2026-00054", Source = "MAIN", Destination = "NORTH", Status = TransferStatus.Draft,
            Notes = "Top up North before the stock count.", CreatedAt = D(14, 8, 0), CreatedBy = Tom,
            Lines = [L(s, PackingTape, 300), L(s, HydraulicOil, 40.5m)],
        });
        t.Add(new MockTransfer
        {
            Id = 55, Number = "TRF-2026-00055", Source = "NORTH", Destination = "SOUTH", Status = TransferStatus.Draft,
            CreatedAt = D(12, 11, 0), CreatedBy = Lena, SubmittedAt = D(12, 11, 1), SubmittedBy = Lena,
            RejectedReason = "South has enough gloves; use its own stock first.", RejectedBy = Priya, RejectedAt = D(12, 15, 0),
            Lines = [L(s, Gloves, 150)],
        });
        t.Add(new MockTransfer
        {
            Id = 56, Number = "TRF-2026-00056", Source = "SOUTH", Destination = "MAIN", Status = TransferStatus.Approved,
            CreatedAt = D(13, 9, 0), CreatedBy = Sam, SubmittedAt = D(13, 9, 1), SubmittedBy = Sam, ApprovedAt = D(13, 12, 0), ApprovedBy = Priya,
            Lines = [L(s, HexNutM8, 2400), L(s, Gloves, 60)],
        });
    }
}
