namespace StockFlow.Web.Components.Shared;

/// <summary>What the user confirmed: optional reason and the dialog's Idempotency-Key (pass it to posting services).</summary>
public sealed record ConfirmContext(string? Reason, Guid IdempotencyKey);

public sealed record ConfirmOptions(
    string Title,
    string Message,
    string ConfirmText = "Confirm",
    bool Destructive = false,
    bool RequireReason = false,
    string ReasonLabel = "Reason",
    Func<ConfirmContext, Task>? OnConfirm = null);
