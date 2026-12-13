namespace StockFlow.Domain.Enums;

// Stored numbers exactly as in 03-data-model.md "Enumerations". All stored as tinyint with a check constraint.

public enum TransactionType : byte
{
    OpeningStock = 1,
    PurchaseReceipt = 2,
    SalesDispatch = 3,
    AdjustmentIncrease = 4,
    AdjustmentDecrease = 5,
    TransferOut = 6,
    TransferIn = 7,
    CustomerReturn = 8, // reserved (D9)
    SupplierReturn = 9, // reserved (D9)
}

public enum PostingSourceType : byte
{
    GoodsReceipt = 1,
    SalesDispatch = 2,
    StockAdjustment = 3,
    TransferDispatch = 4,
    TransferReceipt = 5,
}

public enum PurchaseOrderStatus : byte
{
    Draft = 1,
    Submitted = 2,
    Approved = 3,
    PartiallyReceived = 4,
    FullyReceived = 5,
    Closed = 6,
    Cancelled = 7,
}

public enum SalesOrderStatus : byte
{
    Draft = 1,
    Confirmed = 2,
    PartiallyDispatched = 3,
    FullyDispatched = 4,
    Closed = 5,
    Cancelled = 6,
}

public enum TransferStatus : byte
{
    Draft = 1,
    Submitted = 2,
    Approved = 3,
    InTransit = 4,
    VarianceReview = 5,
    Received = 6,
    Cancelled = 7,
}

public enum AdjustmentStatus : byte
{
    Draft = 1,
    Submitted = 2,
    Posted = 3,
    Reversed = 4,
    Cancelled = 5,
}

/// <summary>Status of goods receipts and sales dispatches.</summary>
public enum PostedDocumentStatus : byte
{
    Draft = 1,
    Posted = 2,
    Reversed = 3,
}

public enum AdjustmentReason : byte
{
    OpeningStock = 1,
    CountCorrection = 2,
    Damaged = 3,
    Expired = 4,
    LostOrStolen = 5,
    Found = 6,
    CustomerReturn = 7,
    SupplierReturn = 8,
    Other = 9,
}

public enum AdjustmentLineMode : byte
{
    Counted = 1,
    Change = 2,
}

/// <summary>Document numbering types; stored as char(3) codes ("PO", "SO", "GRN", "DSP", "TRF", "ADJ").</summary>
public enum DocumentType
{
    PO,
    SO,
    GRN,
    DSP,
    TRF,
    ADJ,
}

public static class EnumDisplay
{
    /// <summary>Human label for a status/enum value: "PartiallyReceived" → "Partially Received".</summary>
    public static string Label(Enum value)
    {
        var name = value.ToString();
        var sb = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1])) sb.Append(' ');
            sb.Append(name[i]);
        }
        return sb.ToString();
    }
}
