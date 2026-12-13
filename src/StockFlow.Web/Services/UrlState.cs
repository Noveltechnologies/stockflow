using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;

namespace StockFlow.Web.Services;

/// <summary>
/// Reads and writes page state in the query string (UI-R7: every filter, tab and paging state is in the URL).
/// Pages declare <c>[SupplyParameterFromQuery]</c> properties and reload in OnParametersSetAsync; components call
/// <see cref="Set"/> which navigates with replace:true so Back still leaves the page.
/// </summary>
public static class UrlState
{
    public static string? Get(NavigationManager nav, string key)
    {
        var query = QueryHelpers.ParseQuery(nav.ToAbsoluteUri(nav.Uri).Query);
        return query.TryGetValue(key, out var v) ? v.ToString() : null;
    }

    public static int? GetInt(NavigationManager nav, string key) =>
        int.TryParse(Get(nav, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

    public static DateOnly? GetDate(NavigationManager nav, string key) =>
        DateOnly.TryParseExact(Get(nav, key), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Sets (or with null removes) query parameters, replacing the history entry.</summary>
    public static void Set(NavigationManager nav, IReadOnlyDictionary<string, object?> values)
    {
        var normalized = values.ToDictionary(kv => kv.Key, kv => kv.Value switch
        {
            null => null,
            string s when string.IsNullOrWhiteSpace(s) => null,
            DateOnly d => (object?)d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => kv.Value,
        });
        var uri = nav.GetUriWithQueryParameters(normalized);
        if (uri != nav.Uri) nav.NavigateTo(uri, new NavigationOptions { ReplaceHistoryEntry = true });
    }

    public static void Set(NavigationManager nav, string key, object? value) => Set(nav, new Dictionary<string, object?> { [key] = value });
}
