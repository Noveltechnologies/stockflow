using StockFlow.Api.Controllers;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Partners;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.MasterData;

/// <summary>Suppliers (S-15, S-16, BR-MD-05, BR-MD-08); no DELETE, deactivate instead.</summary>
[Route(RoutePrefix + "suppliers")]
public sealed class SuppliersController(ISupplierService suppliers) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> List([FromQuery] PartnerFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await suppliers.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await suppliers.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.SuppliersManage)]
    public async Task<IActionResult> Create(SupplierSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await suppliers.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}suppliers/{dto.SupplierId}", dto, $"Supplier {dto.Code} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.SuppliersManage)]
    public async Task<IActionResult> Update(int id, SupplierSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await suppliers.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Supplier {dto.Code} saved");
    }

    [HttpPost("{id:int}/activate")]
    [HasPermission(Permissions.SuppliersManage)]
    public async Task<IActionResult> Activate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await suppliers.ActivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Supplier {dto.Code} activated");
    }

    [HttpPost("{id:int}/deactivate")]
    [HasPermission(Permissions.SuppliersManage)]
    public async Task<IActionResult> Deactivate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await suppliers.DeactivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Supplier {dto.Code} deactivated");
    }

    [HttpGet("{id:int}/deactivation-check")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> DeactivationCheck(int id, CancellationToken cancellationToken) =>
        OkEnvelope(await suppliers.CheckDeactivationAsync(id, cancellationToken));

    /// <summary>The supplier's purchase orders in the user's scope, newest first.</summary>
    [HttpGet("{id:int}/purchase-orders")]
    [HasPermission(Permissions.PurchaseOrdersView)]
    public async Task<IActionResult> PurchaseOrders(int id, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await suppliers.GetPurchaseOrdersAsync(id, page, cancellationToken));

    [HttpGet("export")]
    [HasPermission(Permissions.MasterDataView)]
    [HasPermission(Permissions.ReportsExport)]
    public async Task<IActionResult> Export([FromQuery] PartnerFilter filter, [FromQuery] string? search, [FromQuery] string? format, CancellationToken cancellationToken)
    {
        var file = await suppliers.ExportAsync(filter, search, TabularExport.ParseFormat(format), cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
