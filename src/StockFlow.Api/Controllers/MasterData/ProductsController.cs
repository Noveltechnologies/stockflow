using StockFlow.Api.Controllers;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Products;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.MasterData;

/// <summary>Products (S-08..S-10, BR-MD-01..03, 06, 09); no DELETE, deactivate instead.</summary>
[Route(RoutePrefix + "products")]
public sealed class ProductsController(IProductService products) : ApiControllerBase
{
    /// <summary>Filters: search (SKU, name, barcode), categoryId (a top-level id includes its sub-categories), status (Active default), lowStockOnly.</summary>
    [HttpGet]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> List([FromQuery] ProductFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await products.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await products.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Create(ProductSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await products.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}products/{dto.ProductId}", dto, $"Product {dto.Sku} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Update(int id, ProductSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await products.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Product {dto.Sku} saved");
    }

    [HttpPost("{id:int}/activate")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Activate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await products.ActivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Product {dto.Sku} activated");
    }

    [HttpPost("{id:int}/deactivate")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Deactivate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await products.DeactivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Product {dto.Sku} deactivated");
    }

    [HttpGet("{id:int}/deactivation-check")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> DeactivationCheck(int id, CancellationToken cancellationToken) =>
        OkEnvelope(await products.CheckDeactivationAsync(id, cancellationToken));

    /// <summary>Stock per warehouse in the user's scope: on hand, reserved, available, in transit incoming, minimum, low flag.</summary>
    [HttpGet("{id:int}/stock")]
    [HasPermission(Permissions.InventoryView)]
    public async Task<IActionResult> Stock(int id, CancellationToken cancellationToken) => OkEnvelope(await products.GetStockAsync(id, cancellationToken));

    /// <summary>Ledger rows of the product in scope, newest first.</summary>
    [HttpGet("{id:int}/movements")]
    [HasPermission(Permissions.InventoryView)]
    public async Task<IActionResult> Movements(int id, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await products.GetMovementsAsync(id, page, cancellationToken));

    /// <summary>PO and SO lines of the product not yet complete (each part needs its view permission).</summary>
    [HttpGet("{id:int}/open-orders")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> OpenOrders(int id, CancellationToken cancellationToken) => OkEnvelope(await products.GetOpenOrdersAsync(id, cancellationToken));

    /// <summary>CSV or Excel of the filtered list (Reports.Export).</summary>
    [HttpGet("export")]
    [HasPermission(Permissions.MasterDataView)]
    [HasPermission(Permissions.ReportsExport)]
    public async Task<IActionResult> Export([FromQuery] ProductFilter filter, [FromQuery] string? search, [FromQuery] string? format, CancellationToken cancellationToken)
    {
        var file = await products.ExportAsync(filter, search, TabularExport.ParseFormat(format), cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
