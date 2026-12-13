using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StockFlow.Api.Authorization;
using StockFlow.Api.Controllers;
using StockFlow.Api.Filters;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.IntegrationTests.Infrastructure;

/// <summary>Test-only endpoints (registered by the fixture) that exercise the shared policies, guard and filters.</summary>
[Route(RoutePrefix + "test-probe")]
public sealed class ProbeController(IAuthorizationGuard guard, IStockFlowDbContext db, ICurrentUser user) : ApiControllerBase
{
    [HttpGet("approve-po")]
    [HasPermission(Permissions.PurchaseOrdersApprove)]
    public IActionResult ApprovePermissionOnly() => OkEnvelope("granted");

    [HttpGet("warehouses/{code}")]
    public async Task<IActionResult> Warehouse(string code, CancellationToken ct)
    {
        var warehouse = await db.Warehouses.Where(w => w.Code == code).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(warehouse.WarehouseId);
        return OkEnvelope(warehouse.Code);
    }

    [HttpGet("warehouses")]
    public async Task<IActionResult> Warehouses(CancellationToken ct) =>
        OkEnvelope(await db.Warehouses.InScope(user, w => w.WarehouseId).OrderBy(w => w.Code).Select(w => w.Code).ToListAsync(ct));

    [HttpPost("idempotent")]
    [RequiresIdempotencyKey]
    public IActionResult Idempotent() => OkEnvelope(IdempotencyKey);

    [HttpGet("throw/{kind}")]
    public IActionResult Throw(string kind) => kind switch
    {
        "conflict" => throw new DbUpdateConcurrencyException("stale"),
        "invalid" => throw StockFlow.Domain.Common.DomainException.InvalidTransition("purchase order", "approve", "Draft"),
        _ => throw new InvalidOperationException("secret internal detail"),
    };
}
