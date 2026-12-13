using StockFlow.Api.Controllers;
using StockFlow.Application.Common;
using StockFlow.Application.MasterData;
using StockFlow.Application.MasterData.Categories;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.MasterData;

/// <summary>Categories (S-11, BR-MD-04): two-level tree; no DELETE, deactivate instead.</summary>
[Route(RoutePrefix + "categories")]
public sealed class CategoriesController(ICategoryService categories) : ApiControllerBase
{
    /// <summary>The whole tree as a flat list (each root followed by its sub-categories).</summary>
    [HttpGet]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> List([FromQuery] bool includeInactive = true, CancellationToken cancellationToken = default)
    {
        var items = await categories.ListAsync(includeInactive, cancellationToken);
        return ListEnvelope(new PagedResult<CategoryDto>(items, 1, Math.Max(1, items.Count), items.Count));
    }

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) => OkEnvelope(await categories.GetAsync(id, cancellationToken));

    [HttpPost]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Create(CategorySaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await categories.CreateAsync(request, cancellationToken);
        return CreatedEnvelope($"/{RoutePrefix}categories/{dto.CategoryId}", dto, $"Category {dto.Path} created");
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Update(int id, CategorySaveRequest request, CancellationToken cancellationToken)
    {
        var dto = await categories.UpdateAsync(id, request, cancellationToken);
        return OkEnvelope(dto, $"Category {dto.Path} saved");
    }

    [HttpPost("{id:int}/activate")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Activate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await categories.ActivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Category {dto.Path} activated");
    }

    [HttpPost("{id:int}/deactivate")]
    [HasPermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Deactivate(int id, RowVersionRequest request, CancellationToken cancellationToken)
    {
        var dto = await categories.DeactivateAsync(id, request.RowVersion, cancellationToken);
        return OkEnvelope(dto, $"Category {dto.Path} deactivated");
    }

    /// <summary>What blocks deactivation (active products, active sub-categories), without changing anything.</summary>
    [HttpGet("{id:int}/deactivation-check")]
    [HasPermission(Permissions.MasterDataView)]
    public async Task<IActionResult> DeactivationCheck(int id, CancellationToken cancellationToken) =>
        OkEnvelope(await categories.CheckDeactivationAsync(id, cancellationToken));
}
