namespace StockFlow.Application.Common;

/// <summary>Standard response envelope for every API endpoint (see master document §14).</summary>
public sealed record ApiResponse<T>(bool Success, string? Message, T? Data, IReadOnlyDictionary<string, string[]>? Errors = null)
{
    public static ApiResponse<T> Ok(T data, string? message = null) => new(true, message, data);
    public static ApiResponse<T> Fail(string message, IReadOnlyDictionary<string, string[]>? errors = null) => new(false, message, default, errors);
}

public static class ApiResponse
{
    public static ApiResponse<object> Fail(string message, IReadOnlyDictionary<string, string[]>? errors = null)
        => ApiResponse<object>.Fail(message, errors);
}
