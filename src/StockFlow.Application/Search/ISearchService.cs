namespace StockFlow.Application.Search;

public enum SearchResultKind { Document, Product, Partner }

/// <summary>One global-search hit (U2). <see cref="Url"/> is the Blazor route to open.</summary>
public sealed record SearchResultDto(SearchResultKind Kind, string Title, string? Subtitle, string Url);

/// <summary>
/// Global search (top bar, GET /api/v1/search): up to 8 documents, products and partners, scoped (U2).
/// The implementation (class SearchService in Application/Search) is added by the search feature; until then the
/// Web host registers a no-op fallback.
/// </summary>
public interface ISearchService
{
    Task<IReadOnlyList<SearchResultDto>> SearchAsync(string query, CancellationToken cancellationToken = default);
}
