using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Reports;
using StockFlow.Application.Security;

namespace StockFlow.Application.Auditing;

/// <summary>S-46 filters. Dates are business dates (inclusive); with neither given the last 7 days are shown.</summary>
public sealed class AuditLogFilter
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public Guid? UserId { get; init; }
    public string? Action { get; init; }
    public string? EntityType { get; init; }
    public string? EntityId { get; init; }
}

public sealed record AuditLogListItemDto(long AuditLogId, DateTime OccurredAt, Guid? UserId, string UserName, string Action,
    string EntityType, string EntityId, string Summary, bool HasChanges);

public sealed record AuditLogDto(long AuditLogId, DateTime OccurredAt, Guid? UserId, string UserName, string Action, string EntityType,
    string EntityId, string Summary, string? ChangesJson, string? IpAddress, string CorrelationId);

public sealed record AuditUserOptionDto(Guid UserId, string Name);

public sealed record AuditFilterOptionsDto(IReadOnlyList<string> Actions, IReadOnlyList<string> EntityTypes, IReadOnlyList<AuditUserOptionDto> Users);

/// <summary>The audit log screen and API (S-46, M2-07, AUD-03): read-only, filterable, exportable.</summary>
public interface IAuditLogService
{
    Task<PagedResult<AuditLogListItemDto>> ListAsync(AuditLogFilter filter, PageRequest page, CancellationToken cancellationToken = default);
    Task<AuditLogDto> GetAsync(long id, CancellationToken cancellationToken = default);
    Task<AuditFilterOptionsDto> GetFilterOptionsAsync(CancellationToken cancellationToken = default);

    /// <summary>The whole filtered log as CSV or Excel, up to 100,000 rows (Reports.Export is not required: AuditLog.View).</summary>
    Task<ExportFile> ExportAsync(AuditLogFilter filter, ExportFormat format, CancellationToken cancellationToken = default);

    public const int DefaultDays = 7;
}

public sealed class AuditLogService(IStockFlowDbContext db, IAuthorizationGuard guard, IBusinessClock clock) : IAuditLogService
{
    public async Task<PagedResult<AuditLogListItemDto>> ListAsync(AuditLogFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AuditLogView);
        var query = Filtered(filter, page.SearchTerm);
        var total = await query.CountAsync(cancellationToken);
        // Sort on the entity (same property names as the DTO), then project: EF can't order by a constructor projection.
        var sorted = string.IsNullOrWhiteSpace(page.Sort)
            ? query.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.AuditLogId)
            : query.ApplySort(page.Sort);
        var items = await sorted.Skip(page.Skip).Take(page.SafePageSize)
            .Select(a => new AuditLogListItemDto(a.AuditLogId, a.OccurredAt, a.UserId, a.UserName, a.Action, a.EntityType, a.EntityId, a.Summary,
                a.ChangesJson != null))
            .ToListAsync(cancellationToken);
        return new PagedResult<AuditLogListItemDto>(items, page.SafePage, page.SafePageSize, total);
    }

    public async Task<AuditLogDto> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AuditLogView);
        return await db.AuditLogs.AsNoTracking().Where(a => a.AuditLogId == id)
            .Select(a => new AuditLogDto(a.AuditLogId, a.OccurredAt, a.UserId, a.UserName, a.Action, a.EntityType, a.EntityId, a.Summary,
                a.ChangesJson, a.IpAddress, a.CorrelationId))
            .FirstOrNotFoundAsync(cancellationToken);
    }

    public async Task<AuditFilterOptionsDto> GetFilterOptionsAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AuditLogView);
        var actions = await db.AuditLogs.AsNoTracking().Select(a => a.Action).Distinct().OrderBy(a => a).ToListAsync(cancellationToken);
        var types = await db.AuditLogs.AsNoTracking().Select(a => a.EntityType).Distinct().OrderBy(a => a).ToListAsync(cancellationToken);
        var users = await db.Users.AsNoTracking().OrderBy(u => u.FullName).Select(u => new AuditUserOptionDto(u.Id, u.FullName)).ToListAsync(cancellationToken);
        return new AuditFilterOptionsDto(actions, types, users);
    }

    public async Task<ExportFile> ExportAsync(AuditLogFilter filter, ExportFormat format, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AuditLogView);
        var rows = await Filtered(filter, null).OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.AuditLogId)
            .Take(TabularExport.MaxExportRows + 1)
            .Select(a => new { a.AuditLogId, a.OccurredAt, a.UserName, a.Action, a.EntityType, a.EntityId, a.Summary, a.ChangesJson, a.IpAddress })
            .ToListAsync(cancellationToken);
        TabularExport.EnsureWithinCap(rows.Count);
        var columns = new List<ReportColumn>
        {
            new("id", "Id", ReportColumnType.Integer), new("time", "Time", ReportColumnType.DateTime), new("user", "User"),
            new("action", "Action"), new("entityType", "Entity type"), new("record", "Record"), new("summary", "Summary"),
            new("changes", "Before and after"), new("ip", "IP address"),
        };
        var data = rows.Select(r => new ReportRow([r.AuditLogId, r.OccurredAt, r.UserName, r.Action, r.EntityType, r.EntityId, r.Summary, r.ChangesJson, r.IpAddress]))
            .ToList();
        var result = new ReportResult(columns, data, data.Count, false);
        return TabularExport.Write(result, format, $"audit-log-{clock.Today:yyyyMMdd}", "Audit log", clock);
    }

    private IQueryable<Domain.Audit.AuditLog> Filtered(AuditLogFilter filter, string? search)
    {
        var (from, to) = (filter.From, filter.To);
        if (from is null && to is null) from = clock.Today.AddDays(-(IAuditLogService.DefaultDays - 1));
        var query = db.AuditLogs.AsNoTracking().AsQueryable();
        if (from is { } f) { var start = clock.StartOfBusinessDayUtc(f); query = query.Where(a => a.OccurredAt >= start); }
        if (to is { } t) { var end = clock.StartOfBusinessDayUtc(t.AddDays(1)); query = query.Where(a => a.OccurredAt < end); }
        if (filter.UserId is { } userId) query = query.Where(a => a.UserId == userId);
        if (!string.IsNullOrWhiteSpace(filter.Action)) query = query.Where(a => a.Action == filter.Action);
        if (!string.IsNullOrWhiteSpace(filter.EntityType)) query = query.Where(a => a.EntityType == filter.EntityType);
        if (!string.IsNullOrWhiteSpace(filter.EntityId)) { var id = filter.EntityId.Trim(); query = query.Where(a => a.EntityId == id); }
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(a => a.Summary.Contains(search) || a.UserName.Contains(search));
        return query;
    }
}
