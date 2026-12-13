using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Web.Services;

/// <summary>
/// Turns an exception from an application service into the user message from the UI specification's error
/// table (pages never invent business-rule messages, UI-R5). Use with ErrorBanner, ConfirmDialog and forms.
/// </summary>
public static class ErrorMessages
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");

    public static string CodeOf(Exception ex) => ex switch
    {
        DomainException de => de.Code,
        DbUpdateConcurrencyException => ErrorCodes.VersionConflict,
        _ => ErrorCodes.ServerError,
    };

    public static string For(Exception ex, string? traceId = null)
    {
        var code = CodeOf(ex);
        var details = (ex as DomainException)?.Details;
        return code switch
        {
            ErrorCodes.ValidationFailed => "Please fix the highlighted fields.",
            ErrorCodes.InsufficientStock when details is IReadOnlyList<InsufficientStockLine> { Count: > 0 } lines =>
                string.Join(Environment.NewLine, lines.Select(l =>
                    $"Not enough stock for {l.Sku} at {l.WarehouseName}: {Fmt.Qty(l.Available)} available, {Fmt.Qty(l.Requested)} needed.")),
            ErrorCodes.InsufficientStock => ex.Message,
            ErrorCodes.InvalidTransition when details is InvalidTransitionDetails t =>
                $"This action is no longer available because the document is now {t.Status}. Reload to continue.",
            ErrorCodes.InvalidTransition => "This action is no longer available. Reload to continue.",
            ErrorCodes.SelfApproval => "You can't approve a document you created or submitted.",
            ErrorCodes.InactiveReference when details is InactiveReferenceDetails r => $"{r.Name} is inactive and can't be used.",
            ErrorCodes.InactiveReference => ex.Message,
            ErrorCodes.OverReceipt when details is OverReceiptDetails o =>
                $"Receiving {Fmt.Qty(o.Quantity)} would go over the ordered {Fmt.Qty(o.Ordered)} (tolerance {o.TolerancePercent.ToString("0.##", Culture)} %).",
            ErrorCodes.OverReceipt => ex.Message,
            ErrorCodes.AlreadyPosted => "This document has already been posted.",
            ErrorCodes.VersionConflict => "Someone else changed this record. Reload to see the latest version.",
            ErrorCodes.IdempotencyMismatch => "This request was already sent with different details. Reload and try again.",
            ErrorCodes.Forbidden => "You don't have permission to do this.",
            ErrorCodes.NotFound => "This record doesn't exist or you don't have access to it.",
            ErrorCodes.RateLimited => "Too many attempts. Wait a minute and try again.",
            ErrorCodes.Unauthenticated => "Your session has expired. Sign in again to continue.",
            _ => $"Something went wrong. Try again; if it keeps happening, quote reference {traceId ?? "-"}.",
        };
    }

    /// <summary>Field errors keyed by field path (camelCase), for messages under each form field.</summary>
    public static IReadOnlyDictionary<string, string[]> FieldErrors(Exception ex) =>
        ex is DomainException de
            ? de.Errors.Where(e => e.Field is not null).GroupBy(e => e.Field!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Detail).ToArray(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string[]>();

    public static bool IsVersionConflict(Exception ex) => CodeOf(ex) == ErrorCodes.VersionConflict;

    /// <summary>True for errors that are expected business outcomes (shown to the user, not logged as failures).</summary>
    public static bool IsExpected(Exception ex) => ex is DomainException || ex is DbUpdateConcurrencyException;
}
