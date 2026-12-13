using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.Infrastructure.Security;

/// <summary>
/// ICurrentUser for both API requests and Blazor circuits. The principal comes from the Blazor
/// AuthenticationStateProvider when it is initialised (SSR and interactive circuits), otherwise from
/// HttpContext.User (API controllers, middleware). Roles, permissions and warehouses are loaded from the
/// database by IUserAccessService (cached per scope).
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor http, IServiceProvider services) : ICurrentUser, IPrincipalAccessor
{
    private ClaimsPrincipal? _override;

    /// <summary>Acts as the given principal for the rest of this scope (background work, tests).</summary>
    public void Impersonate(ClaimsPrincipal principal) => _override = principal;

    public ClaimsPrincipal? Principal
    {
        get
        {
            if (_override is not null) return _override;
            var provider = services.GetService<AuthenticationStateProvider>();
            if (provider is not null)
            {
                try
                {
                    var task = provider.GetAuthenticationStateAsync();
                    if (task.IsCompletedSuccessfully) return task.Result.User;
                }
                catch (InvalidOperationException)
                {
                    // Not inside a Blazor render: fall back to HttpContext.
                }
            }
            return http.HttpContext?.User;
        }
    }

    public Guid? UserId =>
        Principal is { Identity.IsAuthenticated: true } p && Guid.TryParse(p.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public bool IsAuthenticated => UserId is not null && Access.IsActive;

    public string? UserName => UserId is null ? null : Principal?.Identity?.Name ?? Access.UserName;

    public string? FullName => UserId is null ? null : Access.FullName;

    public IReadOnlyList<string> Roles => Access.Roles;

    public IReadOnlySet<string> Permissions => Access.Permissions;

    public bool HasPermission(string permission) => IsAuthenticated && Access.Permissions.Contains(permission);

    public bool HasAllWarehouses => IsAuthenticated && Access.HasAllWarehouses;

    public IReadOnlySet<int> WarehouseIds => Access.WarehouseIds;

    public bool CanAccessWarehouse(int warehouseId) => IsAuthenticated && (Access.HasAllWarehouses || Access.WarehouseIds.Contains(warehouseId));

    private UserAccess Access => UserId is { } id ? services.GetRequiredService<IUserAccessService>().Get(id) : UserAccess.None;
}

/// <summary>Request metadata for audit entries: client IP and correlation id.</summary>
public sealed class HttpRequestContext(IHttpContextAccessor http) : IRequestContext
{
    public const string CorrelationItemKey = "StockFlow.CorrelationId";
    private readonly string _fallback = Guid.NewGuid().ToString("N");

    public string? IpAddress => http.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string CorrelationId
    {
        get
        {
            var ctx = http.HttpContext;
            // Normal HTTP request: the id assigned by the correlation middleware.
            if (ctx is not null && !ctx.WebSockets.IsWebSocketRequest && ctx.Items.TryGetValue(CorrelationItemKey, out var id) && id is string s)
                return s;
            // Blazor circuit: the current activity (per hub invocation) or one id per circuit scope.
            return Activity.Current?.TraceId.ToString() ?? _fallback;
        }
    }
}
