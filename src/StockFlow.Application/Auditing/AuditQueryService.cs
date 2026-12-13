using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;

namespace StockFlow.Application.Auditing;

public sealed record AuditEntryDto(long AuditLogId, DateTime OccurredAt, Guid? UserId, string UserName, string Action,
    string EntityType, string EntityId, string Summary, string? ChangesJson);

/// <summary>Reads audit entries. Entity history feeds the HistoryTimeline on detail pages.</summary>
public interface IAuditQueryService
{
    /// <summary>
    /// Events of one record, oldest first. Requires only a signed-in user: the CALLER must already have checked
    /// that the user may see the record (permission + scope) before showing its history.
    /// </summary>
    Task<IReadOnlyList<AuditEntryDto>> GetEntityHistoryAsync(string entityType, string entityId, CancellationToken cancellationToken = default);
}

public sealed class AuditQueryService(IStockFlowDbContext db, ICurrentUser user) : IAuditQueryService
{
    public async Task<IReadOnlyList<AuditEntryDto>> GetEntityHistoryAsync(string entityType, string entityId, CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        return await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == entityType && a.EntityId == entityId)
            .OrderBy(a => a.OccurredAt).ThenBy(a => a.AuditLogId)
            .Select(a => new AuditEntryDto(a.AuditLogId, a.OccurredAt, a.UserId, a.UserName, a.Action, a.EntityType, a.EntityId, a.Summary, a.ChangesJson))
            .ToListAsync(cancellationToken);
    }
}
