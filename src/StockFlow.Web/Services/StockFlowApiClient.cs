using System.Net.Http.Json;

namespace StockFlow.Web.Services;

/// <summary>Response envelope returned by every StockFlow API endpoint.</summary>
public sealed record ApiEnvelope<T>(bool Success, string? Message, T? Data, Dictionary<string, string[]>? Errors);

public sealed record SystemInfo(string Application, string Version, string Environment, DateTime ServerTimeUtc);

/// <summary>Typed HTTP client for the StockFlow API. The web app never touches the database directly.</summary>
public sealed class StockFlowApiClient(HttpClient http)
{
    public async Task<SystemInfo?> GetSystemInfoAsync(CancellationToken ct = default)
    {
        var envelope = await http.GetFromJsonAsync<ApiEnvelope<SystemInfo>>("api/v1/system/info", ct);
        return envelope?.Data;
    }

    /// <summary>Returns true when the API can reach its database.</summary>
    public async Task<bool> IsDatabaseReadyAsync(CancellationToken ct = default)
    {
        using var response = await http.GetAsync("health/ready", ct);
        return response.IsSuccessStatusCode;
    }
}
