namespace StockFlow.Domain.Common;

/// <summary>Error codes exactly as in the API specification (05-api.md).</summary>
public static class ErrorCodes
{
    public const string ValidationFailed = "validation_failed";
    public const string Unauthenticated = "unauthenticated";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string VersionConflict = "version_conflict";
    public const string AlreadyPosted = "already_posted";
    public const string InsufficientStock = "insufficient_stock";
    public const string InvalidTransition = "invalid_transition";
    public const string SelfApproval = "self_approval";
    public const string InactiveReference = "inactive_reference";
    public const string OverReceipt = "over_receipt";
    public const string IdempotencyMismatch = "idempotency_mismatch";
    public const string RateLimited = "rate_limited";
    public const string ServerError = "server_error";
    public const string Unavailable = "unavailable";

    /// <summary>HTTP status for each code (API spec status table).</summary>
    public static int HttpStatusFor(string code) => code switch
    {
        ValidationFailed => 400,
        Unauthenticated => 401,
        Forbidden => 403,
        NotFound => 404,
        VersionConflict or AlreadyPosted => 409,
        InsufficientStock or InvalidTransition or SelfApproval or InactiveReference or OverReceipt or IdempotencyMismatch => 422,
        RateLimited => 429,
        Unavailable => 503,
        _ => 500,
    };
}
