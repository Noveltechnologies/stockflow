using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;

namespace StockFlow.Application.MasterData.Units;

public sealed record UnitOfMeasureListItemDto
{
    public int UnitOfMeasureId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public bool AllowsDecimal { get; init; }
    public int ProductCount { get; init; }
    public bool IsActive { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record UnitOfMeasureDto(
    int UnitOfMeasureId, string Code, string Name, bool AllowsDecimal, bool IsActive, int ProductCount, byte[] RowVersion,
    IReadOnlyList<string> AllowedActions) : IHasAllowedActions
{
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record UnitOfMeasureSaveRequest(string? Code, string? Name, bool AllowsDecimal, byte[]? RowVersion = null);

public sealed record UnitOfMeasureFilter
{
    public ActiveFilter Status { get; init; } = ActiveFilter.All;
}

/// <summary>Unit option for the product form (active units only).</summary>
public sealed record UnitOptionDto(int UnitOfMeasureId, string Code, string Name, bool AllowsDecimal);

public interface IUnitOfMeasureService
{
    Task<PagedResult<UnitOfMeasureListItemDto>> ListAsync(UnitOfMeasureFilter filter, PageRequest page, CancellationToken cancellationToken = default);
    Task<UnitOfMeasureDto> GetAsync(int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<UnitOptionDto>> GetActiveOptionsAsync(CancellationToken cancellationToken = default);
    Task<UnitOfMeasureDto> CreateAsync(UnitOfMeasureSaveRequest request, CancellationToken cancellationToken = default);
    Task<UnitOfMeasureDto> UpdateAsync(int id, UnitOfMeasureSaveRequest request, CancellationToken cancellationToken = default);
    Task<UnitOfMeasureDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<UnitOfMeasureDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default);
    Task<ExportFile> ExportAsync(UnitOfMeasureFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default);
}

public sealed class UnitOfMeasureService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IAuditWriter audit, IBusinessClock clock)
    : IUnitOfMeasureService
{
    public const string EntityType = "UnitOfMeasure";

    public async Task<PagedResult<UnitOfMeasureListItemDto>> ListAsync(UnitOfMeasureFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await Query(filter, page.SearchTerm).ToPagedResultAsync(page, "code", cancellationToken);
    }

    public async Task<UnitOfMeasureDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var u = await Query(new UnitOfMeasureFilter(), null).Where(x => x.UnitOfMeasureId == id).FirstOrNotFoundAsync(cancellationToken);
        return new UnitOfMeasureDto(u.UnitOfMeasureId, u.Code, u.Name, u.AllowsDecimal, u.IsActive, u.ProductCount, u.RowVersion,
            MasterDataActions.For(user, Permissions.ProductsManage, u.IsActive));
    }

    public async Task<IReadOnlyList<UnitOptionDto>> GetActiveOptionsAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await db.UnitsOfMeasure.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.Code)
            .Select(u => new UnitOptionDto(u.UnitOfMeasureId, u.Code, u.Name, u.AllowsDecimal)).ToListAsync(cancellationToken);
    }

    public async Task<UnitOfMeasureDto> CreateAsync(UnitOfMeasureSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var (code, name) = await ValidateAsync(null, request, cancellationToken);
        var unit = new UnitOfMeasure { Code = code, Name = name, AllowsDecimal = request.AllowsDecimal, IsActive = true };
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            db.UnitsOfMeasure.Add(unit);
            var changes = AuditWriter.ChangesOf(db.Entry(unit));
            changes.Remove(nameof(UnitOfMeasure.UnitOfMeasureId));
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, unit.UnitOfMeasureId.ToString(), $"Unit {unit.Code} created", changes);
            await db.SaveChangesAsync(ct);
            return unit.UnitOfMeasureId;
        }, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<UnitOfMeasureDto> UpdateAsync(int id, UnitOfMeasureSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var unit = await db.UnitsOfMeasure.Where(u => u.UnitOfMeasureId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(unit, request.RowVersion);
        var (code, name) = await ValidateAsync(unit, request, cancellationToken);
        unit.Code = code;
        unit.Name = name;
        unit.AllowsDecimal = request.AllowsDecimal;
        audit.WriteUpdate(unit, EntityType, id.ToString(), $"Unit {unit.Code} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<UnitOfMeasureDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var unit = await db.UnitsOfMeasure.Where(u => u.UnitOfMeasureId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(unit, rowVersion);
        if (!unit.IsActive)
        {
            unit.IsActive = true;
            audit.Write(AuditActions.Activate, EntityType, id.ToString(), $"Unit {unit.Code} activated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(false, true) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<UnitOfMeasureDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ProductsManage);
        var unit = await db.UnitsOfMeasure.Where(u => u.UnitOfMeasureId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(unit, rowVersion);
        if (unit.IsActive)
        {
            var blockers = await DeactivationChecks.ForUnitAsync(db, id, cancellationToken);
            if (blockers.Count > 0) throw MasterDataRules.DeactivationBlocked($"Unit {unit.Code}", blockers);
            unit.IsActive = false;
            audit.Write(AuditActions.Deactivate, EntityType, id.ToString(), $"Unit {unit.Code} deactivated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(true, false) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        _ = await db.UnitsOfMeasure.AsNoTracking().Where(u => u.UnitOfMeasureId == id).Select(u => u.UnitOfMeasureId).FirstOrNotFoundAsync(cancellationToken);
        var blockers = await DeactivationChecks.ForUnitAsync(db, id, cancellationToken);
        return new DeactivationCheckDto(blockers.Count == 0, blockers);
    }

    public async Task<ExportFile> ExportAsync(UnitOfMeasureFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        guard.Require(Permissions.ReportsExport);
        var rows = await Query(filter, MasterDataRules.Clean(search)).OrderBy(u => u.Code).Take(TabularExport.MaxRows).ToListAsync(cancellationToken);
        return TabularExport.Build("units", format,
        [
            new ExportColumn<UnitOfMeasureListItemDto>("Code", u => u.Code),
            new("Name", u => u.Name),
            new("AllowsDecimal", u => u.AllowsDecimal, ExportValueKind.Boolean),
            new("Products", u => u.ProductCount),
            new("Status", u => u.Status),
        ], rows, clock.UtcNow, "Units");
    }

    /// <summary>Code required (≤ 10, upper-cased, unique); name required (≤ 50). Shared with CSV import.</summary>
    private async Task<(string Code, string Name)> ValidateAsync(UnitOfMeasure? existing, UnitOfMeasureSaveRequest request, CancellationToken ct)
    {
        var code = MasterDataRules.NormalizeCode(request.Code);
        var v = new ValidationBuilder()
            .Required(code, "code", "Code", 10)
            .Required(request.Name, "name", "Name", 50);
        v.ThrowIfAny();
        if (await db.UnitsOfMeasure.AnyAsync(u => u.Code == code && (existing == null || u.UnitOfMeasureId != existing.UnitOfMeasureId), ct))
            throw AppException.Validation("code", $"Unit code {code} is already used.");
        if (existing is not null && existing.AllowsDecimal && !request.AllowsDecimal
            && await db.Products.AnyAsync(p => p.UnitOfMeasureId == existing.UnitOfMeasureId && p.HasTransactions, ct))
            throw AppException.Validation("allowsDecimal", "Decimals can't be switched off: products with this unit already have transactions.");
        return (code, request.Name!.Trim());
    }

    private IQueryable<UnitOfMeasureListItemDto> Query(UnitOfMeasureFilter filter, string? search)
    {
        var q = db.UnitsOfMeasure.AsNoTracking();
        q = filter.Status switch
        {
            ActiveFilter.Active => q.Where(u => u.IsActive),
            ActiveFilter.Inactive => q.Where(u => !u.IsActive),
            _ => q,
        };
        if (search is not null) q = q.Where(u => u.Code.Contains(search) || u.Name.Contains(search));
        return q.Select(u => new UnitOfMeasureListItemDto
        {
            UnitOfMeasureId = u.UnitOfMeasureId,
            Code = u.Code,
            Name = u.Name,
            AllowsDecimal = u.AllowsDecimal,
            ProductCount = db.Products.Count(p => p.UnitOfMeasureId == u.UnitOfMeasureId),
            IsActive = u.IsActive,
            RowVersion = u.RowVersion,
        });
    }
}
