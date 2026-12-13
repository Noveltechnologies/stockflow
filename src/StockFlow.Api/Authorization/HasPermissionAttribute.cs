using Microsoft.AspNetCore.Authorization;

namespace StockFlow.Api.Authorization;

/// <summary>
/// Requires a permission from <c>StockFlow.Application.Security.Permissions</c> (dynamic policy per permission name).
/// Example: <c>[HasPermission(Permissions.PurchaseOrdersApprove)]</c>. Services must still call IAuthorizationGuard,
/// because pages call services directly.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class HasPermissionAttribute(string permission) : AuthorizeAttribute(permission)
{
    public string Permission { get; } = permission;
}
