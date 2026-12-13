using StockFlow.Application.Common;

namespace StockFlow.Application.Security;

/// <summary>
/// Server-side permission and scope checks for application services (call at the start of every use case).
/// Permission missing → 403 forbidden. Warehouse out of scope → 404 not_found (never 403, per spec).
/// </summary>
public interface IAuthorizationGuard
{
    /// <summary>Throws unauthenticated (401) if not signed in, forbidden (403) if the permission is missing.</summary>
    void Require(string permission);

    /// <summary>Requires at least one of the permissions.</summary>
    void RequireAny(params string[] permissions);

    /// <summary>Throws not_found (404) when the warehouse is outside the user's scope.</summary>
    void RequireWarehouse(int warehouseId);

    /// <summary>Permission plus warehouse scope.</summary>
    void Require(string permission, int warehouseId);
}

public sealed class AuthorizationGuard(ICurrentUser user) : IAuthorizationGuard
{
    public void Require(string permission)
    {
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        if (!user.HasPermission(permission)) throw AppException.Forbidden(permission);
    }

    public void RequireAny(params string[] permissions)
    {
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        if (!permissions.Any(user.HasPermission)) throw AppException.Forbidden(string.Join(" or ", permissions));
    }

    public void RequireWarehouse(int warehouseId)
    {
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        if (!user.CanAccessWarehouse(warehouseId)) throw AppException.NotFound();
    }

    public void Require(string permission, int warehouseId)
    {
        Require(permission);
        RequireWarehouse(warehouseId);
    }
}
