using StockFlow.Domain.Common;

namespace StockFlow.Application.Common;

/// <summary>Success envelope (05-api.md): <c>{ success: true, message, data }</c>.</summary>
public sealed record ApiResponse<T>(bool Success, string? Message, T? Data)
{
    public static ApiResponse<T> Ok(T data, string? message = null) => new(true, message, data);
}

/// <summary>List payload: <c>data: { items, page, pageSize, totalCount }</c>.</summary>
public sealed record ListData<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public static ListData<T> From(PagedResult<T> page) => new(page.Items, page.Page, page.PageSize, page.TotalCount);
}

/// <summary>Error envelope (05-api.md): <c>{ success: false, message, errors: [{code, field, detail}], traceId }</c>.</summary>
public sealed record ApiErrorResponse(bool Success, string Message, IReadOnlyList<FieldError> Errors, string? TraceId)
{
    public static ApiErrorResponse From(string code, string message, IReadOnlyList<FieldError>? errors, string? traceId) =>
        new(false, message, errors is { Count: > 0 } ? errors : [new FieldError(code, null, message)], traceId);
}

public static class ApiResponse
{
    public static ApiResponse<T> Ok<T>(T data, string? message = null) => ApiResponse<T>.Ok(data, message);

    public static ApiResponse<ListData<T>> List<T>(PagedResult<T> page, string? message = null) =>
        ApiResponse<ListData<T>>.Ok(ListData<T>.From(page), message);
}
