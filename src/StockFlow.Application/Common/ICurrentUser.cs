namespace StockFlow.Application.Common;

/// <summary>
/// The signed-in user, available in API requests and inside Blazor circuits. Permissions, roles and warehouse
/// scope are loaded from the database once per scope (refreshed after 5 minutes in long-lived circuits).
/// </summary>
public interface ICurrentUser
{
    Guid? UserId { get; }
    string? UserName { get; }
    string? FullName { get; }
    bool IsAuthenticated { get; }
    IReadOnlyList<string> Roles { get; }
    IReadOnlySet<string> Permissions { get; }
    bool HasPermission(string permission);
    /// <summary>True when the user holds System Administrator, Inventory Manager or Viewer.</summary>
    bool HasAllWarehouses { get; }
    /// <summary>Warehouses from UserWarehouseAccess (meaningful only when <see cref="HasAllWarehouses"/> is false).</summary>
    IReadOnlySet<int> WarehouseIds { get; }
    bool CanAccessWarehouse(int warehouseId);
}

/// <summary>Request metadata for audit entries.</summary>
public interface IRequestContext
{
    string? IpAddress { get; }
    string CorrelationId { get; }
}

public static class CurrentUserExtensions
{
    /// <summary>The user id, or <see cref="StockFlow.Domain.Common.SystemUser.Id"/> when nobody is signed in.</summary>
    public static Guid UserIdOrSystem(this ICurrentUser user) => user.UserId ?? StockFlow.Domain.Common.SystemUser.Id;

    /// <summary>The user id; throws unauthenticated when nobody is signed in.</summary>
    public static Guid RequireUserId(this ICurrentUser user) => user.UserId ?? throw AppException.Unauthenticated();
}
