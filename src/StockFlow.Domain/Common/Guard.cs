namespace StockFlow.Domain.Common;

internal static class Guard
{
    public static string Reason(string? reason, string field = "reason")
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw DomainException.Validation(field, "A reason is required.");
        reason = reason.Trim();
        if (reason.Length > 500)
            throw DomainException.Validation(field, "The reason can be at most 500 characters.");
        return reason;
    }
}
