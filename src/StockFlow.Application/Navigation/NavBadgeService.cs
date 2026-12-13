using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Navigation;

/// <summary>Approver count badges in the left navigation. Null = the user is not an approver for that item (no badge).</summary>
public sealed record NavBadgeCounts(int? PurchaseOrders, int? Adjustments, int? Transfers);

public interface INavBadgeService
{
    Task<NavBadgeCounts> GetCountsAsync(CancellationToken cancellationToken = default);
}

public sealed class NavBadgeService(IStockFlowDbContext db, ICurrentUser user) : INavBadgeService
{
    public async Task<NavBadgeCounts> GetCountsAsync(CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated) return new NavBadgeCounts(null, null, null);
        int? po = null, adj = null, trf = null;
        if (user.HasPermission(Permissions.PurchaseOrdersApprove))
            po = await db.PurchaseOrders.AsNoTracking().Where(p => p.Status == PurchaseOrderStatus.Submitted)
                .InScope(user, p => p.WarehouseId).CountAsync(cancellationToken);
        if (user.HasPermission(Permissions.AdjustmentsApprove))
            adj = await db.StockAdjustments.AsNoTracking().Where(a => a.Status == AdjustmentStatus.Submitted)
                .InScope(user, a => a.WarehouseId).CountAsync(cancellationToken);
        if (user.HasPermission(Permissions.TransfersApprove))
            trf = await db.StockTransfers.AsNoTracking()
                .Where(t => t.Status == TransferStatus.Submitted || t.Status == TransferStatus.VarianceReview)
                .InScopeAny(user, t => t.SourceWarehouseId, t => t.DestinationWarehouseId).CountAsync(cancellationToken);
        return new NavBadgeCounts(po, adj, trf);
    }
}
