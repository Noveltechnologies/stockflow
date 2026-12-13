using StockFlow.Application.Search;

namespace StockFlow.Web.Services;

/// <summary>Fallback until the search module adds Application/Search/SearchService (registered with TryAdd).</summary>
public sealed class NoOpSearchService : ISearchService
{
    public Task<IReadOnlyList<SearchResultDto>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SearchResultDto>>([]);
}
