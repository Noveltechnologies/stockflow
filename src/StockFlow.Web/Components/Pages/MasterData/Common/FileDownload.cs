using Microsoft.JSInterop;
using StockFlow.Application.Exports;

namespace StockFlow.Web.Components.Pages.MasterData.Common;

/// <summary>Sends an <see cref="ExportFile"/> to the browser as a download (JS module wwwroot/js/sf-download.js).</summary>
public static class FileDownload
{
    public static async Task SaveAsync(IJSRuntime js, ExportFile file)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./js/sf-download.js");
        using var stream = new MemoryStream(file.Content);
        using var reference = new DotNetStreamReference(stream);
        await module.InvokeVoidAsync("downloadFileFromStream", file.FileName, file.ContentType, reference);
    }
}
