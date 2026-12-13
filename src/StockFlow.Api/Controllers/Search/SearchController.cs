using StockFlow.Application.Search;

namespace StockFlow.Api.Controllers.Search;

/// <summary>
/// Global search (U2): up to 8 documents, products and partners, scoped. Needs Inventory.View OR MasterData.View;
/// [HasPermission] can only express AND, so the service checks the either-or (403 forbidden otherwise).
/// </summary>
[Route(RoutePrefix + "search")]
public sealed class SearchController(ISearchService search) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string? q, CancellationToken cancellationToken) =>
        OkEnvelope(await search.SearchAsync(q ?? "", cancellationToken));
}
