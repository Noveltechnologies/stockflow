using StockFlow.Api.Controllers;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Partners;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.MasterData;

/// <summary>Customers (S-17, S-18, BR-MD-05, BR-MD-08); no DELETE, deactivate instead.</summary>
[Route(RoutePrefix + "customers")]
public sealed class CustomersController(ICustomerService customers) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> List([FromQuery] PartnerFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await customers.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await customers.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.CustomersManage)]
    public async Task<IActionResult> Create(CustomerSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await customers.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}customers/{dto.CustomerId}", dto, $"Customer {dto.Code} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.CustomersManage)]
    public async Task<IActionResult> Update(int id, CustomerSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await customers.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Customer {dto.Code} saved");
    }

    [HttpPost("{id:int}/activate")]
    [HasPermission(Permissions.CustomersManage)]
    public async Task<IActionResult> Activate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await customers.ActivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Customer {dto.Code} activated");
    }

    [HttpPost("{id:int}/deactivate")]
    [HasPermission(Permissions.CustomersManage)]
    public async Task<IActionResult> Deactivate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await customers.DeactivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Customer {dto.Code} deactivated");
    }

    [HttpGet("{id:int}/deactivation-check")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> DeactivationCheck(int id, CancellationToken cancellationToken) =>
        OkEnvelope(await customers.CheckDeactivationAsync(id, cancellationToken));

    /// <summary>The customer's sales orders in the user's scope, newest first.</summary>
    [HttpGet("{id:int}/sales-orders")]
    [HasPermission(Permissions.SalesOrdersView)]
    public async Task<IActionResult> SalesOrders(int id, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await customers.GetSalesOrdersAsync(id, page, cancellationToken));

    [HttpGet("export")]
    [HasPermission(Permissions.MasterDataView)]
    [HasPermission(Permissions.ReportsExport)]
    public async Task<IActionResult> Export([FromQuery] PartnerFilter filter, [FromQuery] string? search, [FromQuery] string? format, CancellationToken cancellationToken)
    {
        var file = await customers.ExportAsync(filter, search, TabularExport.ParseFormat(format), cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
