using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Security;

namespace StockFlow.Application.Account;

/// <summary>GET /api/v1/auth/me (UI-R4): profile, roles, permissions and warehouses of the signed-in user.</summary>
public sealed record MeDto(
    Guid UserId,
    string UserName,
    string? Email,
    string FullName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    bool HasAllWarehouses,
    IReadOnlyList<WarehouseRefDto> Warehouses);

public interface IProfileService
{
    Task<MeDto> GetMeAsync(CancellationToken cancellationToken = default);
}

public sealed class ProfileService(IStockFlowDbContext db, ICurrentUser user, IUserAccessService access) : IProfileService
{
    public async Task<MeDto> GetMeAsync(CancellationToken cancellationToken = default)
    {
        var userId = user.RequireUserId();
        var a = await access.GetAsync(userId, cancellationToken);
        var warehouses = await db.Warehouses.AsNoTracking()
            .Where(w => w.IsActive && (a.HasAllWarehouses || a.WarehouseIds.Contains(w.WarehouseId)))
            .OrderBy(w => w.Name).Select(w => new WarehouseRefDto(w.WarehouseId, w.Code, w.Name)).ToListAsync(cancellationToken);
        return new MeDto(userId, a.UserName, a.Email, a.FullName, a.Roles,
            Permissions.All.Where(a.Permissions.Contains).ToList(), a.HasAllWarehouses, warehouses);
    }
}
