using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Adjustments;

/// <summary>Shared helpers of the stock document services (adjustments and transfers).</summary>
internal static class StockDocHelpers
{
    public static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    /// <summary>Same format as the UI's Fmt.Money ("#,0.00").</summary>
    public static string Money(decimal value) => value.ToString("#,0.00", Culture);

    public static string Qty(decimal value) => value.ToString("#,0.####", Culture);

    /// <summary>Half away from zero, 2 decimals (contract: line values).</summary>
    public static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// rowVersion handling (BR-GEN-06): missing → validation_failed; different from the loaded row → version_conflict;
    /// then sets it as the original value so a concurrent writer between load and save also gets 409.
    /// </summary>
    public static void CheckVersion<T>(IStockFlowDbContext db, T entity, byte[]? rowVersion) where T : class, IHasRowVersion
    {
        if (rowVersion is null || rowVersion.Length == 0) throw AppException.Validation("rowVersion", "rowVersion is required.");
        if (!entity.RowVersion.AsSpan().SequenceEqual(rowVersion)) throw AppException.VersionConflict();
        db.SetOriginalRowVersion(entity, rowVersion);
    }

    /// <summary>Optional reason/comment: trimmed, ≤ 500 characters, null when blank.</summary>
    public static string? OptionalReason(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > 500) throw AppException.Validation(field, "The reason can be at most 500 characters.");
        return trimmed;
    }

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Full names (fallback: user name) of the given users.</summary>
    public static async Task<Dictionary<Guid, string>> UserNamesAsync(IStockFlowDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (list.Count == 0) return [];
        var users = await db.Users.AsNoTracking().Where(u => list.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName }).ToListAsync(ct);
        var result = users.ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.UserName ?? "" : u.FullName);
        if (list.Contains(SystemUser.Id) && !result.ContainsKey(SystemUser.Id)) result[SystemUser.Id] = SystemUser.UserName;
        return result;
    }

    public static string? Name(this Dictionary<Guid, string> names, Guid? id) =>
        id is { } g ? names.GetValueOrDefault(g) ?? "" : null;

    /// <summary>Latest reject audit entry of a document (who and when; there are no columns for it).</summary>
    public static async Task<(Guid? UserId, string? UserName, DateTime? At)> LatestRejectAsync(IStockFlowDbContext db, string entityType, int id, CancellationToken ct)
    {
        var key = id.ToString(Culture);
        var entry = await db.AuditLogs.AsNoTracking()
            .Where(l => l.EntityType == entityType && l.EntityId == key && l.Action == Domain.Audit.AuditActions.Reject)
            .OrderByDescending(l => l.OccurredAt).ThenByDescending(l => l.AuditLogId)
            .Select(l => new { l.UserId, l.UserName, l.OccurredAt })
            .FirstOrDefaultAsync(ct);
        return entry is null ? (null, null, null) : (entry.UserId, entry.UserName, entry.OccurredAt);
    }

    /// <summary>Replaces short sort aliases ("number" → "adjustmentNumber") keeping the direction prefix.</summary>
    public static string? MapSort(string? sort, IReadOnlyDictionary<string, string> aliases)
    {
        if (string.IsNullOrWhiteSpace(sort)) return sort;
        return string.Join(',', sort.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(part =>
        {
            var prefix = part.StartsWith('-') ? "-" : "";
            var name = part.TrimStart('-', '+');
            return prefix + (aliases.TryGetValue(name, out var mapped) ? mapped : name);
        }));
    }

    /// <summary>True when a sort spec names the given field (with or without a leading "-").</summary>
    public static bool SortsBy(string? sort, string field, out bool descending)
    {
        descending = false;
        if (string.IsNullOrWhiteSpace(sort)) return false;
        var first = sort.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        descending = first.StartsWith('-');
        return string.Equals(first.TrimStart('-', '+'), field, StringComparison.OrdinalIgnoreCase);
    }
}
