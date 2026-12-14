using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using StockFlow.Api.Controllers.Purchasing;
using StockFlow.Api.Filters;
using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Sales;

/// <summary>Sales dispatches (05-api "Sales dispatches"; S-37, S-38). Post and reverse need an Idempotency-Key header.</summary>
[Route(RoutePrefix + "sales-dispatches")]
public sealed class SalesDispatchesController(ISalesDispatchService dispatches) : ApiControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.SalesOrdersView)]
    public async Task<IActionResult> List([FromQuery] SalesDispatchFilter filter, [FromQuery] PageRequest page, CancellationToken cancellationToken) =>
        ListEnvelope(await dispatches.ListAsync(filter, page, cancellationToken));

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.SalesOrdersView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await dispatches.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.SalesDispatchesPost)]
    public async Task<IActionResult> Create(SalesDispatchSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await dispatches.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}sales-dispatches/{dto.SalesDispatchId}", dto, $"{dto.DispatchNumber} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.SalesDispatchesPost)]
    public async Task<IActionResult> Update(int id, SalesDispatchSaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await dispatches.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"{dto.DispatchNumber} saved");
    }

    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.SalesDispatchesPost)]
    public async Task<IActionResult> Delete(int id, [FromQuery] string? rowVersion,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DocumentActionRequest? body, CancellationToken cancellationToken)
    {
        await dispatches.DeleteAsync(id, OrderApi.DeleteRowVersion(body, rowVersion), cancellationToken);
        return OkEnvelope<object?>(null, "Dispatch deleted");
    }

    [HttpPost("{id:int}/post")]
    [HasPermission(Permissions.SalesDispatchesPost)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Post(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await dispatches.PostAsync(id, OrderApi.RowVersion(request), IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, $"{dto.DispatchNumber} posted");
    }

    [HttpPost("{id:int}/reverse")]
    [HasPermission(Permissions.ReversalsPost)]
    [RequiresIdempotencyKey]
    public async Task<IActionResult> Reverse(int id, DocumentActionRequest request, CancellationToken cancellationToken)
    {
        var dto = await dispatches.ReverseAsync(id, request.Reason ?? "", OrderApi.RowVersion(request), IdempotencyKey, cancellationToken);
        return OkEnvelope(dto, $"{dto.DispatchNumber} reversed");
    }

    /// <summary>Delivery note (no prices).</summary>
    [HttpGet("{id:int}/pdf")]
    [HasPermission(Permissions.SalesOrdersView)]
    [Produces(OrderApi.PdfContentType, "application/json")]
    public async Task<IActionResult> Pdf(int id, CancellationToken cancellationToken)
    {
        var dto = await dispatches.GetAsync(id, cancellationToken);
        return File(await dispatches.GetPdfAsync(id, cancellationToken), OrderApi.PdfContentType, $"{dto.DispatchNumber}.pdf");
    }
}
