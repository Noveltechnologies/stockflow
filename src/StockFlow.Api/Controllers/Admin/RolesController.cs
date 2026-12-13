using StockFlow.Application.Common;
using StockFlow.Application.RoleAdmin;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Admin;

/// <summary>Roles and permissions (S-44, M2-02). Roles.Manage.</summary>
[Route(RoutePrefix)]
[HasPermission(Permissions.RolesManage)]
public sealed class RolesController(IRoleAdminService roles) : ApiControllerBase
{
    [HttpGet("roles")]
    [ProducesResponseType<ApiResponse<IReadOnlyList<RoleDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) => OkEnvelope(await roles.ListAsync(ct));

    [HttpGet("roles/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => OkEnvelope(await roles.GetAsync(id, ct));

    [HttpPut("roles/{id:guid}/permissions")]
    public async Task<IActionResult> UpdatePermissions(Guid id, RolePermissionsSaveRequest request, CancellationToken ct) =>
        OkEnvelope(await roles.UpdatePermissionsAsync(id, request, ct), "Permissions saved");

    /// <summary>The permission catalogue grouped by area.</summary>
    [HttpGet("permissions")]
    public IActionResult PermissionCatalog() => OkEnvelope(roles.GetPermissionCatalog());
}
