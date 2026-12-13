using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Api;

public static class ApiServiceCollectionExtensions
{
    /// <summary>Adds MVC controllers from this assembly (application part), JSON options and the validation envelope.</summary>
    public static IMvcBuilder AddStockFlowApi(this IServiceCollection services) =>
        services.AddControllers()
            .AddApplicationPart(typeof(ApiServiceCollectionExtensions).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .ConfigureApiBehaviorOptions(options =>
            {
                // Model-binding/data-annotation failures use the same error envelope (400 validation_failed).
                options.InvalidModelStateResponseFactory = context =>
                {
                    var errors = context.ModelState
                        .Where(kv => kv.Value?.Errors.Count > 0)
                        .SelectMany(kv => kv.Value!.Errors.Select(e => new FieldError(ErrorCodes.ValidationFailed,
                            ToCamelCase(kv.Key.TrimStart('$', '.')), string.IsNullOrEmpty(e.ErrorMessage) ? "The value is not valid." : e.ErrorMessage)))
                        .ToList();
                    return new BadRequestObjectResult(ApiErrorResponse.From(ErrorCodes.ValidationFailed, "Please fix the highlighted fields.",
                        errors, context.HttpContext.TraceIdentifier));
                };
            });

    private static string ToCamelCase(string key) => string.IsNullOrEmpty(key) ? key : char.ToLowerInvariant(key[0]) + key[1..];
}
