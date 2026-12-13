using MudBlazor;

namespace StockFlow.Web.Services;

/// <summary>Toasts (UI page state "Success": a toast naming the document, e.g. "PO-2026-00012 approved").</summary>
public sealed class Toaster(ISnackbar snackbar)
{
    public void Success(string message) => snackbar.Add(message, Severity.Success);

    public void Info(string message) => snackbar.Add(message, Severity.Info);

    public void Warning(string message) => snackbar.Add(message, Severity.Warning);

    public void Error(Exception ex, string? traceId = null) => snackbar.Add(ErrorMessages.For(ex, traceId), Severity.Error);

    public void Error(string message) => snackbar.Add(message, Severity.Error);
}
