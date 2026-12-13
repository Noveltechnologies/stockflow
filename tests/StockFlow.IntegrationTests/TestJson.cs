using System.Net.Http.Json;
using System.Text.Json;

namespace StockFlow.IntegrationTests;

internal static class TestJson
{
    public static async Task<JsonElement> JsonAsync(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>());

    public static string ErrorCode(this JsonElement body) => body.GetProperty("errors")[0].GetProperty("code").GetString()!;
}
