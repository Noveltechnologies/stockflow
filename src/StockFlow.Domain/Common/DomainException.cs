namespace StockFlow.Domain.Common;

/// <summary>One entry of the error envelope's <c>errors</c> list: <c>{ code, field, detail }</c>.</summary>
public sealed record FieldError(string Code, string? Field, string Detail);

/// <summary>
/// A broken business rule. <see cref="Code"/> is one of <see cref="ErrorCodes"/>; the API maps it to an HTTP
/// status and the error envelope, the Blazor UI maps it to the user message from the UI specification.
/// </summary>
public class DomainException : Exception
{
    public DomainException(string code, string message, IReadOnlyList<FieldError>? errors = null, object? details = null)
        : base(message)
    {
        Code = code;
        Errors = errors ?? [];
        Details = details;
    }

    /// <summary>Kept for older call sites: a generic business-rule violation (422 invalid_transition).</summary>
    public DomainException(string message) : this(ErrorCodes.InvalidTransition, message) { }

    public string Code { get; }

    public IReadOnlyList<FieldError> Errors { get; }

    /// <summary>Optional structured data, e.g. <see cref="InsufficientStockLine"/> list for insufficient_stock.</summary>
    public object? Details { get; }

    public static DomainException InvalidTransition(string documentType, string action, object status) =>
        new(ErrorCodes.InvalidTransition,
            $"Action '{action}' is not allowed for a {documentType} in status {status}.",
            [new FieldError(ErrorCodes.InvalidTransition, "status", $"{status}")],
            new InvalidTransitionDetails(documentType, action, status.ToString() ?? ""));

    public static DomainException SelfApproval(string documentType) =>
        new(ErrorCodes.SelfApproval, $"You can't approve a {documentType} you created or submitted.");

    public static DomainException Validation(string field, string detail) =>
        new(ErrorCodes.ValidationFailed, detail, [new FieldError(ErrorCodes.ValidationFailed, field, detail)]);
}

/// <summary>Details of an invalid_transition error (the document's current status is shown to the user).</summary>
public sealed record InvalidTransitionDetails(string DocumentType, string Action, string Status);

/// <summary>One short line of an insufficient_stock error.</summary>
public sealed record InsufficientStockLine(
    int ProductId, string Sku, int WarehouseId, string WarehouseName, decimal Available, decimal Requested, int? LineId = null);
