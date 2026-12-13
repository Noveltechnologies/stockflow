namespace StockFlow.Web.Mocks.StockDocs;

/// <summary>Sorting for mock lists: <c>sort=field</c> or <c>sort=-field</c>, field = list DTO property name (any case).</summary>
internal static class MockSort
{
    public static IEnumerable<T> Apply<T>(IEnumerable<T> rows, string? sort, Func<T, object> defaultKey, Dictionary<string, Func<T, object>> keys)
    {
        if (string.IsNullOrWhiteSpace(sort)) return rows.OrderByDescending(defaultKey);
        var descending = sort.StartsWith('-');
        var name = sort.TrimStart('-', '+').Trim().ToLowerInvariant();
        if (!keys.TryGetValue(name, out var key)) return rows.OrderByDescending(defaultKey);
        return descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
    }
}
