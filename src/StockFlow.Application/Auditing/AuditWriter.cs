using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Auditing;

/// <summary>Before/after of one changed field (AUD-02).</summary>
public sealed record FieldChange(object? Before, object? After);

/// <summary>
/// Adds AuditLog rows to the current DbContext so they commit in the same transaction as the change (BR-GEN-04).
/// Never calls SaveChanges itself. User, IP and correlation id are filled from the current request.
/// </summary>
public interface IAuditWriter
{
    /// <param name="action">One of <see cref="AuditActions"/>.</param>
    /// <param name="entityType">Entity name, e.g. "PurchaseOrder".</param>
    /// <param name="entityId">Primary key as text.</param>
    /// <param name="summary">Human-readable line, e.g. "PO-2026-00012 approved".</param>
    /// <param name="changes">Optional before/after values: a dictionary of <see cref="FieldChange"/> or any object (serialized as JSON).</param>
    AuditLog Write(string action, string entityType, string entityId, string summary, object? changes = null);

    /// <summary>Writes an Update entry whose ChangesJson holds the before/after of every modified property of a tracked entity. Call before SaveChanges.</summary>
    AuditLog WriteUpdate<TEntity>(TEntity entity, string entityType, string entityId, string summary) where TEntity : class;

    /// <summary>For events without a signed-in user (sign-in, failed sign-in): explicit user snapshot.</summary>
    AuditLog WriteFor(Guid? userId, string userName, string action, string entityType, string entityId, string summary, object? changes = null);
}

public sealed class AuditWriter(IStockFlowDbContext db, ICurrentUser user, IRequestContext request, IBusinessClock clock) : IAuditWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> IgnoredProperties =
        ["RowVersion", "CreatedAt", "CreatedBy", "ModifiedAt", "ModifiedBy", "ConcurrencyStamp", "SecurityStamp", "PasswordHash"];

    public AuditLog Write(string action, string entityType, string entityId, string summary, object? changes = null) =>
        WriteFor(user.UserId, user.UserName ?? SystemUser.UserName, action, entityType, entityId, summary, changes);

    public AuditLog WriteUpdate<TEntity>(TEntity entity, string entityType, string entityId, string summary) where TEntity : class
    {
        db.ChangeTracker.DetectChanges();
        return Write(AuditActions.Update, entityType, entityId, summary, ChangesOf(db.Entry(entity)));
    }

    public AuditLog WriteFor(Guid? userId, string userName, string action, string entityType, string entityId, string summary, object? changes = null)
    {
        var entry = new AuditLog
        {
            OccurredAt = clock.UtcNow,
            UserId = userId,
            UserName = Truncate(string.IsNullOrEmpty(userName) ? SystemUser.UserName : userName, 256),
            Action = Truncate(action, 40),
            EntityType = Truncate(entityType, 100),
            EntityId = Truncate(entityId, 50),
            Summary = Truncate(summary, 500),
            ChangesJson = changes is null ? null : JsonSerializer.Serialize(changes, Json),
            IpAddress = request.IpAddress is { } ip ? Truncate(ip, 45) : null,
            CorrelationId = Truncate(request.CorrelationId, 64),
        };
        db.AuditLogs.Add(entry);
        return entry;
    }

    /// <summary>Before/after of modified properties (excluding row version and standard columns).</summary>
    public static Dictionary<string, FieldChange> ChangesOf(EntityEntry entry)
    {
        var result = new Dictionary<string, FieldChange>();
        foreach (var p in entry.Properties)
        {
            if (IgnoredProperties.Contains(p.Metadata.Name)) continue;
            if (entry.State == EntityState.Added) { result[p.Metadata.Name] = new FieldChange(null, p.CurrentValue); continue; }
            if (!p.IsModified || Equals(p.OriginalValue, p.CurrentValue)) continue;
            result[p.Metadata.Name] = new FieldChange(p.OriginalValue, p.CurrentValue);
        }
        return result;
    }

    /// <summary>Before/after of public properties that differ between two snapshots (e.g. DTOs).</summary>
    public static Dictionary<string, FieldChange> Diff<T>(T before, T after)
    {
        var result = new Dictionary<string, FieldChange>();
        foreach (var p in typeof(T).GetProperties().Where(p => p.CanRead && !IgnoredProperties.Contains(p.Name)))
        {
            var b = p.GetValue(before);
            var a = p.GetValue(after);
            if (b is System.Collections.IEnumerable && b is not string) continue;
            if (!Equals(b, a)) result[p.Name] = new FieldChange(b, a);
        }
        return result;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
