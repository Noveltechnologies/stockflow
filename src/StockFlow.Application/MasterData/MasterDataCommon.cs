using System.Net.Mail;
using System.Text.RegularExpressions;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.MasterData;

/// <summary>Body of activate/deactivate actions: the row version the client last saw (BR-GEN-06).</summary>
public sealed record RowVersionRequest(byte[]? RowVersion);

/// <summary>Status filter of master-data lists (default Active, S-08).</summary>
public enum ActiveFilter { Active, Inactive, All }

/// <summary>One reason why a record can't be deactivated (BR-MD-06/07/08): stock at a warehouse or an open document.</summary>
public sealed record DeactivationBlocker(string Kind, string Reference, string Detail);

/// <summary>Result of a deactivation pre-check, shown by pages before they ask for confirmation.</summary>
public sealed record DeactivationCheckDto(bool CanDeactivate, IReadOnlyList<DeactivationBlocker> Blockers);

/// <summary>Details of a blocked deactivation (422 invalid_transition): the record and every blocking item.</summary>
public sealed record DeactivationBlockedDetails(string Name, IReadOnlyList<DeactivationBlocker> Blockers);

/// <summary>Master-data actions returned in <c>allowedActions</c> on detail DTOs.</summary>
public static class MasterDataActions
{
    public const string Edit = "edit";
    public const string Activate = "activate";
    public const string Deactivate = "deactivate";

    public static IReadOnlyList<string> For(ICurrentUser user, string managePermission, bool isActive)
    {
        if (!user.HasPermission(managePermission)) return [];
        return [Edit, isActive ? Deactivate : Activate];
    }
}

/// <summary>"Open" documents (01-business-rules: any status other than Cancelled, Closed, Fully Received, Fully Dispatched, Received or Posted).</summary>
public static class OpenStatuses
{
    public static readonly PurchaseOrderStatus[] PurchaseOrders =
        [PurchaseOrderStatus.Draft, PurchaseOrderStatus.Submitted, PurchaseOrderStatus.Approved, PurchaseOrderStatus.PartiallyReceived];

    public static readonly SalesOrderStatus[] SalesOrders =
        [SalesOrderStatus.Draft, SalesOrderStatus.Confirmed, SalesOrderStatus.PartiallyDispatched];

    public static readonly TransferStatus[] Transfers =
        [TransferStatus.Draft, TransferStatus.Submitted, TransferStatus.Approved, TransferStatus.InTransit, TransferStatus.VarianceReview];

    /// <summary>Draft and Submitted. Reversed adjustments are finished work (they already offset a posting), so they are not open.</summary>
    public static readonly AdjustmentStatus[] Adjustments = [AdjustmentStatus.Draft, AdjustmentStatus.Submitted];

    /// <summary>Goods receipts and dispatches: only Draft is open.</summary>
    public static readonly PostedDocumentStatus[] PostedDocuments = [PostedDocumentStatus.Draft];
}

/// <summary>Field rules shared by the forms, the API and CSV import (same messages everywhere).</summary>
public static partial class MasterDataRules
{
    public const int SkuMaxLength = 50;

    [GeneratedRegex("^[A-Z0-9_.-]{1,50}$")]
    private static partial Regex SkuPattern();

    /// <summary>BR-MD-01: trimmed and upper-cased (invariant).</summary>
    public static string NormalizeSku(string? sku) => (sku ?? "").Trim().ToUpperInvariant();

    public static bool IsValidSku(string sku) => SkuPattern().IsMatch(sku);

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string NormalizeCode(string? value) => (value ?? "").Trim().ToUpperInvariant();

    public static bool IsValidEmail(string email)
    {
        if (email.Length > 256 || email.Contains(' ')) return false;
        try
        {
            var address = new MailAddress(email);
            return address.Address == email && email.Contains('.', StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static ValidationBuilder Email(this ValidationBuilder v, string? email, string field) =>
        v.MaxLength(email, field, "Email", 256)
         .When(email is { Length: > 0 and <= 256 } && !IsValidEmail(email.Trim()), field, "Enter a valid email address.");

    public static ValidationBuilder NonNegativeDecimal(this ValidationBuilder v, decimal? value, string field, string label, bool allowsDecimal = true)
    {
        if (value is not { } d) return v;
        if (d < 0) return v.Add(field, $"{label} can't be negative.");
        if (decimal.Round(d, 4) != d) return v.Add(field, $"{label} can have at most 4 decimals.");
        if (!allowsDecimal && decimal.Truncate(d) != d) return v.Add(field, "This unit accepts whole numbers only.");
        return v;
    }

    /// <summary>422 invalid_transition listing every blocker (BR-MD-06/07/08).</summary>
    public static AppException DeactivationBlocked(string name, IReadOnlyList<DeactivationBlocker> blockers) =>
        new(ErrorCodes.InvalidTransition,
            $"{name} can't be deactivated: {string.Join("; ", blockers.Select(b => b.Detail))}.",
            blockers.Select(b => new FieldError(ErrorCodes.InvalidTransition, "blockers", b.Detail)).ToList(),
            new DeactivationBlockedDetails(name, blockers));

    /// <summary>A duplicate value (unique rule) as a field validation error.</summary>
    public static AppException Duplicate(string field, string detail) => AppException.Validation(field, detail);

    public static string StatusLabel(bool isActive) => isActive ? "Active" : "Inactive";
}
