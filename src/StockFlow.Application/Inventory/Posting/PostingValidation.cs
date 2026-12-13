using StockFlow.Application.Common;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Inventory.Posting;

/// <summary>Shape checks on posting requests (400 validation_failed). Pure; unit tested.</summary>
public static class PostingValidation
{
    /// <summary>Transaction types that bring stock in (+) for each source type; the rest take it out (−).</summary>
    public static bool IsInbound(TransactionType type) =>
        type is TransactionType.OpeningStock or TransactionType.PurchaseReceipt or TransactionType.AdjustmentIncrease
            or TransactionType.TransferIn or TransactionType.CustomerReturn;

    /// <summary>Which transaction types a source document may post.</summary>
    public static bool IsAllowed(PostingSourceType source, TransactionType type) => source switch
    {
        PostingSourceType.GoodsReceipt => type == TransactionType.PurchaseReceipt,
        PostingSourceType.SalesDispatch => type == TransactionType.SalesDispatch,
        PostingSourceType.StockAdjustment => type is TransactionType.OpeningStock or TransactionType.AdjustmentIncrease or TransactionType.AdjustmentDecrease,
        PostingSourceType.TransferDispatch => type == TransactionType.TransferOut,
        PostingSourceType.TransferReceipt => type == TransactionType.TransferIn,
        _ => false,
    };

    public static void ValidatePost(PostingRequest request)
    {
        var errors = new List<FieldError>();
        CheckHeader(request.SourceType, request.SourceId, request.IdempotencyKey, errors);
        if (request.Lines is null || request.Lines.Count == 0)
        {
            errors.Add(Error("lines", "Add at least one line."));
        }
        else
        {
            for (var i = 0; i < request.Lines.Count; i++)
            {
                var line = request.Lines[i];
                var field = $"lines[{i}]";
                if (line.ProductId <= 0) errors.Add(Error($"{field}.productId", "Product is required."));
                if (line.WarehouseId <= 0) errors.Add(Error($"{field}.warehouseId", "Warehouse is required."));
                if (!Enum.IsDefined(line.TransactionType) || !IsAllowed(request.SourceType, line.TransactionType))
                    errors.Add(Error($"{field}.transactionType", $"{line.TransactionType} can't be posted by a {EnumDisplay.Label(request.SourceType)}."));
                if (line.Quantity == 0) errors.Add(Error($"{field}.quantity", "Quantity can't be 0."));
                else if (!HasAtMost4Decimals(line.Quantity)) errors.Add(Error($"{field}.quantity", "Quantity has at most 4 decimals."));
                else if (IsInbound(line.TransactionType) != line.Quantity > 0)
                    errors.Add(Error($"{field}.quantity", $"{EnumDisplay.Label(line.TransactionType)} needs a {(IsInbound(line.TransactionType) ? "positive" : "negative")} quantity."));
                if (line.UnitCost is < 0) errors.Add(Error($"{field}.unitCost", "Unit cost can't be negative."));
                if (line.UpdatesAverageCost && (line.Quantity <= 0 || line.UnitCost is null))
                    errors.Add(Error($"{field}.unitCost", "A line that sets the average cost needs a positive quantity and a unit cost."));
                if (line.ConsumesReservation && (line.Quantity >= 0 || line.TransactionType != TransactionType.SalesDispatch))
                    errors.Add(Error($"{field}.consumesReservation", "Only sales dispatch lines (negative quantity) consume a reservation."));
            }
        }
        if (errors.Count > 0) throw AppException.Validation(errors);
    }

    public static void ValidateReversal(ReversalRequest request)
    {
        var errors = new List<FieldError>();
        CheckHeader(request.SourceType, request.SourceId, request.IdempotencyKey, errors);
        if (errors.Count > 0) throw AppException.Validation(errors);
    }

    public static void ValidateReservations(IReadOnlyList<ReservationLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var errors = new List<FieldError>();
        if (lines.Count == 0) errors.Add(Error("lines", "Add at least one line."));
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.ProductId <= 0) errors.Add(Error($"lines[{i}].productId", "Product is required."));
            if (line.WarehouseId <= 0) errors.Add(Error($"lines[{i}].warehouseId", "Warehouse is required."));
            if (line.Quantity <= 0) errors.Add(Error($"lines[{i}].quantity", "Quantity must be greater than 0."));
            else if (!HasAtMost4Decimals(line.Quantity)) errors.Add(Error($"lines[{i}].quantity", "Quantity has at most 4 decimals."));
        }
        if (errors.Count > 0) throw AppException.Validation(errors);
    }

    public static bool HasAtMost4Decimals(decimal value) => decimal.Round(value, 4) == value;

    private static void CheckHeader(PostingSourceType sourceType, int sourceId, Guid key, List<FieldError> errors)
    {
        if (!Enum.IsDefined(sourceType)) errors.Add(Error("sourceType", "Unknown source type."));
        if (sourceId <= 0) errors.Add(Error("sourceId", "Source document is required."));
        if (key == Guid.Empty) errors.Add(Error("idempotencyKey", "An Idempotency-Key is required."));
    }

    private static FieldError Error(string field, string detail) => new(ErrorCodes.ValidationFailed, field, detail);
}
