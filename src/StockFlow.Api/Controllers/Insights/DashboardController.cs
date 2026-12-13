using StockFlow.Application.Common;
using StockFlow.Application.Dashboard;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Insights;

/// <summary>Dashboard figures (S-07, M8-01, U3). Dashboard.View; figures follow warehouse scope.</summary>
[Route(RoutePrefix + "dashboard")]
[HasPermission(Permissions.DashboardView)]
public sealed class DashboardController(IDashboardService dashboard) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<ApiResponse<DashboardDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] int? warehouseId, CancellationToken ct) => OkEnvelope(await dashboard.GetAsync(warehouseId, ct));
}
