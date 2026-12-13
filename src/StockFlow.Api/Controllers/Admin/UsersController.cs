using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Application.UserAdmin;

namespace StockFlow.Api.Controllers.Admin;

/// <summary>User administration (S-42/S-43, M2-06). Users.Manage.</summary>
[Route(RoutePrefix + "users")]
[HasPermission(Permissions.UsersManage)]
public sealed class UsersController(IUserAdminService users) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<ApiResponse<ListData<UserListItemDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] UserFilter filter, [FromQuery] PageRequest page, CancellationToken ct) =>
        ListEnvelope(await users.ListAsync(filter, page, ct));

    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken ct) => OkEnvelope(await users.GetFormOptionsAsync(ct));

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ApiResponse<UserDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) => OkEnvelope(await users.GetAsync(id, ct));

    [HttpPost]
    [ProducesResponseType<ApiResponse<UserDto>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(UserSaveRequest request, CancellationToken ct)
    {
        var user = await users.CreateAsync(request, ct);
        return CreatedEnvelope($"/{RoutePrefix}users/{user.Id}", user, $"User {user.FullName} created");
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UserSaveRequest request, CancellationToken ct) =>
        OkEnvelope(await users.UpdateAsync(id, request, ct), "User saved");

    [HttpPost("{id:guid}/activate")]
    public async Task<IActionResult> Activate(Guid id, RowVersionRequest? request, CancellationToken ct) =>
        OkEnvelope(await users.ActivateAsync(id, request?.RowVersion, ct), "User activated");

    [HttpPost("{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id, RowVersionRequest? request, CancellationToken ct) =>
        OkEnvelope(await users.DeactivateAsync(id, request?.RowVersion, ct), "User deactivated");

    [HttpPost("{id:guid}/send-password-reset")]
    public async Task<IActionResult> SendPasswordReset(Guid id, CancellationToken ct)
    {
        await users.SendPasswordResetAsync(id, ct);
        return OkEnvelope(new { sent = true }, "Password-reset email sent");
    }

    [HttpPut("{id:guid}/roles")]
    public async Task<IActionResult> SetRoles(Guid id, UserRolesRequest request, CancellationToken ct) =>
        OkEnvelope(await users.SetRolesAsync(id, request, ct), "Roles saved");

    [HttpPut("{id:guid}/warehouses")]
    public async Task<IActionResult> SetWarehouses(Guid id, UserWarehousesRequest request, CancellationToken ct) =>
        OkEnvelope(await users.SetWarehousesAsync(id, request, ct), "Warehouses saved");
}
