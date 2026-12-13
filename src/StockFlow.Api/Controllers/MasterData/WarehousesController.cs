using StockFlow.Api.Controllers;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Warehouses;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.MasterData;

/// <summary>Warehouses (S-13, S-14, BR-MD-05, BR-MD-07); no DELETE, deactivate instead.</summary>
[Route(RoutePrefix + "warehouses")]
public sealed class WarehousesController(IWarehouseService warehouses) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> List([FromQuery] WarehouseFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await warehouses.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await warehouses.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.WarehousesManage)]
    public async Task<IActionResult> Create(WarehouseSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await warehouses.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}warehouses/{dto.WarehouseId}", dto, $"Warehouse {dto.Code} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.WarehousesManage)]
    public async Task<IActionResult> Update(int id, WarehouseSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await warehouses.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Warehouse {dto.Code} saved");
    }

    [HttpPost("{id:int}/activate")]
    [HasPermission(Permissions.WarehousesManage)]
    public async Task<IActionResult> Activate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await warehouses.ActivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Warehouse {dto.Code} activated");
    }

    [HttpPost("{id:int}/deactivate")]
    [HasPermission(Permissions.WarehousesManage)]
    public async Task<IActionResult> Deactivate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await warehouses.DeactivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Warehouse {dto.Code} deactivated");
    }

    [HttpGet("{id:int}/deactivation-check")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> DeactivationCheck(int id, CancellationToken cancellationToken) =>
        OkEnvelope(await warehouses.CheckDeactivationAsync(id, cancellationToken));

    /// <summary>Balances of this warehouse (in scope only, else 404).</summary>
    [HttpGet("{id:int}/stock")]
    [HasPermission(Permissions.InventoryView)]
    public async Task<IActionResult> Stock(int id, [FromQuery] PageRequest page, [FromQuery] bool hideZero = true, CancellationToken cancellationToken = default) =>
        ListEnvelope(await warehouses.GetStockAsync(id, hideZero, page, cancellationToken));

    /// <summary>Users with access: assigned users and users whose roles cover all warehouses (Warehouses.Manage or Users.Manage).</summary>
    [HttpGet("{id:int}/users")]
    public async Task<IActionResult> Users(int id, CancellationToken cancellationToken) =>
        OkEnvelope(await warehouses.GetUsersWithAccessAsync(id, cancellationToken));

    [HttpGet("export")]
    [HasPermission(Permissions.MasterDataView)]
    [HasPermission(Permissions.ReportsExport)]
    public async Task<IActionResult> Export([FromQuery] WarehouseFilter filter, [FromQuery] string? search, [FromQuery] string? format, CancellationToken cancellationToken)
    {
        var file = await warehouses.ExportAsync(filter, search, TabularExport.ParseFormat(format), cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
