using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StockFlow.Application.Notifications;

namespace StockFlow.Infrastructure.Notifications;

/// <summary>
/// Checks once a minute whether the daily low-stock digest is due (M8-04). Disabled in the Testing environment
/// and with <c>LowStockDigest:WorkerEnabled=false</c> (tests call ILowStockDigestService directly).
/// </summary>
public sealed class LowStockDigestWorker(IServiceScopeFactory scopes, IHostEnvironment environment, IConfiguration configuration,
    ILogger<LowStockDigestWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (environment.IsEnvironment("Testing") || !configuration.GetValue("LowStockDigest:WorkerEnabled", true)) return;
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<ILowStockDigestService>().SendIfDueAsync(stoppingToken);
                if (result.Sent)
                    logger.LogInformation("Low-stock digest for {Date} sent to {Count} recipient(s) with {Items} item(s)",
                        result.BusinessDate, result.Recipients.Count, result.Lines.Count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Low-stock digest check failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
