using StockFlow.Domain.Common;

namespace StockFlow.Application.Common;

/// <summary>
/// Application error with a code from <see cref="ErrorCodes"/> (05-api.md). The global exception handler maps
/// it (and any <see cref="DomainException"/>) to the error envelope; Blazor pages show the message from the UI
/// specification's error table via the Web ErrorMessages helper.
/// </summary>
public class AppException : DomainException
{
    public AppException(string code, string message, IReadOnlyList<FieldError>? errors = null, object? details = null)
        : base(code, message, errors, details) { }

    public int StatusCode => ErrorCodes.HttpStatusFor(Code);

    public static AppException NotFound(string? what = null) =>
        new(ErrorCodes.NotFound, what is null ? "This record doesn't exist or you don't have access to it." : $"{what} was not found.");

    public static AppException Forbidden(string? permission = null) =>
        new(ErrorCodes.Forbidden, "You don't have permission to do this.",
            permission is null ? null : [new FieldError(ErrorCodes.Forbidden, null, $"Requires {permission}.")]);

    public static AppException Unauthenticated() => new(ErrorCodes.Unauthenticated, "Sign in to continue.");

    public static new AppException Validation(string field, string detail) =>
        new(ErrorCodes.ValidationFailed, "Please fix the highlighted fields.", [new FieldError(ErrorCodes.ValidationFailed, field, detail)]);

    public static AppException Validation(IReadOnlyList<FieldError> errors) =>
        new(ErrorCodes.ValidationFailed, "Please fix the highlighted fields.", errors);

    public static AppException VersionConflict() =>
        new(ErrorCodes.VersionConflict, "Someone else changed this record. Reload to see the latest version.");

    public static AppException AlreadyPosted(string? number = null) =>
        new(ErrorCodes.AlreadyPosted, number is null ? "This document has already been posted." : $"{number} has already been posted.");

    public static AppException InactiveReference(string name, string? field = null) =>
        new(ErrorCodes.InactiveReference, $"{name} is inactive and can't be used.",
            [new FieldError(ErrorCodes.InactiveReference, field, $"{name} is inactive and can't be used.")], new InactiveReferenceDetails(name));

    public static AppException InsufficientStock(IReadOnlyList<InsufficientStockLine> lines) =>
        new(ErrorCodes.InsufficientStock,
            lines.Count == 1 ? Describe(lines[0]) : $"Not enough stock for {lines.Count} lines.",
            lines.Select((l, i) => new FieldError(ErrorCodes.InsufficientStock, l.LineId is null ? $"lines[{i}].quantity" : $"lines[{l.LineId}].quantity", Describe(l))).ToList(),
            lines);

    public static AppException OverReceipt(decimal quantity, decimal ordered, decimal tolerancePercent, string? field = null) =>
        new(ErrorCodes.OverReceipt, $"Receiving {quantity:0.####} would go over the ordered {ordered:0.####} (tolerance {tolerancePercent:0.##} %).",
            [new FieldError(ErrorCodes.OverReceipt, field, $"Ordered {ordered:0.####}, tolerance {tolerancePercent:0.##} %.")],
            new OverReceiptDetails(quantity, ordered, tolerancePercent));

    public static AppException IdempotencyMismatch() =>
        new(ErrorCodes.IdempotencyMismatch, "This request was already sent with different details. Reload and try again.");

    public static AppException RateLimited() => new(ErrorCodes.RateLimited, "Too many attempts. Wait a minute and try again.");

    public static AppException Unavailable() => new(ErrorCodes.Unavailable, "The service is busy. Try again in a moment.");

    private static string Describe(InsufficientStockLine l) =>
        $"Not enough stock for {l.Sku} at {l.WarehouseName}: {l.Available:0.####} available, {l.Requested:0.####} needed.";
}

public sealed record InactiveReferenceDetails(string Name);

public sealed record OverReceiptDetails(decimal Quantity, decimal Ordered, decimal TolerancePercent);
