using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
using StockFlow.Application.Common;

namespace StockFlow.Api.Filters;

/// <summary>
/// Marks an action that posts stock (05-api.md †): the <c>Idempotency-Key</c> header must be present and a UUID,
/// otherwise 400 validation_failed. The parsed key is available as <c>ApiControllerBase.IdempotencyKey</c>
/// (or <c>HttpContext.GetIdempotencyKey()</c>) and is passed to the application service.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequiresIdempotencyKeyAttribute : Attribute, IResourceFilter
{
    public const string HeaderName = "Idempotency-Key";
    internal const string ItemKey = "StockFlow.IdempotencyKey";

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var values = context.HttpContext.Request.Headers[HeaderName];
        if (values.Count != 1 || !Guid.TryParse(values[0], out var key) || key == Guid.Empty)
            throw AppException.Validation(HeaderName, "An Idempotency-Key header with a UUID is required for this action.");
        context.HttpContext.Items[ItemKey] = key;
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}

public static class IdempotencyHttpContextExtensions
{
    /// <summary>The key validated by <see cref="RequiresIdempotencyKeyAttribute"/>.</summary>
    public static Guid GetIdempotencyKey(this HttpContext context) =>
        context.Items.TryGetValue(RequiresIdempotencyKeyAttribute.ItemKey, out var v) && v is Guid g
            ? g
            : throw new InvalidOperationException("The action is not marked with [RequiresIdempotencyKey].");
}
