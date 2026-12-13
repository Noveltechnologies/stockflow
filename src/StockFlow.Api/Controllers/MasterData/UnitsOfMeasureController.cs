using StockFlow.Api.Controllers;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Units;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.MasterData;

/// <summary>Units of measure (S-12); no DELETE, deactivate instead.</summary>
[Route(RoutePrefix + "units-of-measure")]
public sealed class UnitsOfMeasureController(IUnitOfMeasureService units) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> List([FromQuery] UnitOfMeasureFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await units.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await units.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Create(UnitOfMeasureSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await units.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}units-of-measure/{dto.UnitOfMeasureId}", dto, $"Unit {dto.Code} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Update(int id, UnitOfMeasureSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await units.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Unit {dto.Code} saved");
    }

    [HttpPost("{id:int}/activate")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Activate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await units.ActivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Unit {dto.Code} activated");
    }

    [HttpPost("{id:int}/deactivate")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Deactivate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await units.DeactivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Unit {dto.Code} deactivated");
    }

    [HttpGet("{id:int}/deactivation-check")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> DeactivationCheck(int id, CancellationToken cancellationToken) =>
        OkEnvelope(await units.CheckDeactivationAsync(id, cancellationToken));

    /// <summary>CSV or Excel of the filtered list (Reports.Export).</summary>
    [HttpGet("export")]
    [HasPermission(Permissions.MasterDataView)]
    [HasPermission(Permissions.ReportsExport)]
    public async Task<IActionResult> Export([FromQuery] UnitOfMeasureFilter filter, [FromQuery] string? search, [FromQuery] string? format, CancellationToken cancellationToken)
    {
        var file = await units.ExportAsync(filter, search, TabularExport.ParseFormat(format), cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
