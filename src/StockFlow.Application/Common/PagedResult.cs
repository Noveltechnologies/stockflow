namespace StockFlow.Application.Common;

/// <summary>
/// Paging/sorting/search request (05-api.md): page from 1, pageSize default 25 max 100, sort "field" or "-field".
/// Bind it from the query string in controllers (<c>[FromQuery] PageRequest page</c>) and from URL state in pages.
/// </summary>
public sealed record PageRequest
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    public PageRequest() { }

    public PageRequest(int page, int pageSize, string? sort = null, string? search = null)
    {
        Page = page;
        PageSize = pageSize;
        Sort = sort;
        Search = search;
    }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = DefaultPageSize;
    public string? Sort { get; init; }
    public string? Search { get; init; }

    public int SafePage => Page < 1 ? 1 : Page;
    public int SafePageSize => PageSize < 1 ? DefaultPageSize : Math.Min(PageSize, MaxPageSize);
    public int Skip => (SafePage - 1) * SafePageSize;
    public string? SearchTerm => string.IsNullOrWhiteSpace(Search) ? null : Search.Trim();
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public static PagedResult<T> Empty(PageRequest request) => new([], request.SafePage, request.SafePageSize, 0);

    public PagedResult<TOut> Map<TOut>(Func<T, TOut> map) => new(Items.Select(map).ToList(), Page, PageSize, TotalCount);
}
