using System.Text.Json;
using System.Threading.RateLimiting;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.Web.Hosting;

public sealed class RateLimitingOptions
{
    public const string Section = "RateLimiting";
    /// <summary>Sign-in attempts per minute per client IP (05-api.md: 10).</summary>
    public int SignInPerMinute { get; set; } = 10;
    /// <summary>API requests per minute per signed-in user (05-api.md: 300).</summary>
    public int ApiPerUserPerMinute { get; set; } = 300;
}

public static class RateLimitingSetup
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Global limiter: sign-in POSTs per IP, /api requests per user; 429 rate_limited.</summary>
    public static IServiceCollection AddStockFlowRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(RateLimitingOptions.Section).Get<RateLimitingOptions>() ?? new RateLimitingOptions();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            {
                if (IsSignInAttempt(ctx.Request))
                    return RateLimitPartition.GetFixedWindowLimiter("sign-in:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = options.SignInPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
                if (ctx.Request.Path.StartsWithSegments("/api") && ctx.User.Identity?.IsAuthenticated == true)
                    return RateLimitPartition.GetFixedWindowLimiter("user:" + ctx.User.Identity.Name,
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = options.ApiPerUserPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
                return RateLimitPartition.GetNoLimiter("none");
            });
            o.OnRejected = async (context, ct) =>
            {
                var http = context.HttpContext;
                const string message = "Too many attempts. Wait a minute and try again.";
                if (http.Request.Path.StartsWithSegments("/api"))
                {
                    http.Response.ContentType = "application/json";
                    await http.Response.WriteAsync(JsonSerializer.Serialize(ApiErrorResponse.From(ErrorCodes.RateLimited, message, null, http.TraceIdentifier), Json), ct);
                }
                else
                {
                    http.Response.ContentType = "text/plain; charset=utf-8";
                    await http.Response.WriteAsync(message, ct);
                }
            };
        });
        return services;
    }

    private static bool IsSignInAttempt(HttpRequest request) =>
        HttpMethods.IsPost(request.Method) &&
        (request.Path.Equals("/sign-in", StringComparison.OrdinalIgnoreCase) || request.Path.Equals("/api/v1/auth/sign-in", StringComparison.OrdinalIgnoreCase));
}
