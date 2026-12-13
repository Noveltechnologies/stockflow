using Microsoft.JSInterop;
using StockFlow.Application.Reports;

namespace StockFlow.Web.Components.Pages.Reports;

/// <summary>Saves an export (CSV/Excel) in the browser from an interactive page (js/file-download.js, no inline script).</summary>
public static class FileDownload
{
    public static async Task SaveAsync(IJSRuntime js, ExportFile file)
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./js/file-download.js");
        using var stream = new MemoryStream(file.Content);
        using var reference = new DotNetStreamReference(stream);
        await module.InvokeVoidAsync("saveFile", file.FileName, file.ContentType, reference);
    }
}
