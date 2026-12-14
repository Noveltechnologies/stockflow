using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;

namespace StockFlow.Api.Controllers.Purchasing;

/// <summary>Request helpers shared by the purchasing and sales controllers.</summary>
internal static class OrderApi
{
    public const string PdfContentType = "application/pdf";

    /// <summary>Row version of a DELETE: JSON body <c>{ rowVersion }</c> or query <c>?rowVersion=base64</c>.</summary>
    public static byte[] DeleteRowVersion(DocumentActionRequest? body, string? rowVersion)
    {
        if (body?.RowVersion is { Length: > 0 } fromBody) return fromBody;
        if (!string.IsNullOrWhiteSpace(rowVersion))
        {
            try { return Convert.FromBase64String(rowVersion); }
            catch (FormatException) { throw AppException.Validation("rowVersion", "rowVersion must be base64."); }
        }
        throw AppException.Validation("rowVersion", "rowVersion is required.");
    }

    public static byte[] RowVersion(DocumentActionRequest? body) =>
        body?.RowVersion is { Length: > 0 } rv ? rv : throw AppException.Validation("rowVersion", "rowVersion is required.");
}
