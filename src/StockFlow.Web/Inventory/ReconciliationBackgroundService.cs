using StockFlow.Application.Common;
using StockFlow.Application.Inventory;

namespace StockFlow.Web.Inventory;

/// <summary>
/// M4-08: runs the R12 ledger reconciliation every night (default 02:00 in the business time zone). A non-zero
/// difference is logged as an error ("ALERT ...") and written to the audit log by <see cref="IReconciliationJobService"/>.
/// Settings: <c>Inventory:Reconciliation:Enabled</c> (default true), <c>Inventory:Reconciliation:RunAt</c> ("HH:mm").
/// </summary>
public sealed class ReconciliationBackgroundService(
    IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<ReconciliationBackgroundService> logger) : BackgroundService
{
    public const string Section = "Inventory:Reconciliation";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue($"{Section}:Enabled", true))
        {
            logger.LogInformation("Nightly ledger reconciliation is disabled");
            return;
        }
        var runAt = TimeOnly.TryParse(configuration[$"{Section}:RunAt"], System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : new TimeOnly(2, 0);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var delay = await DelayUntilNextRunAsync(runAt);
                logger.LogInformation("Next ledger reconciliation in {Delay}", delay);
                await Task.Delay(delay, time, stoppingToken);
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Nightly ledger reconciliation failed");
                try { await Task.Delay(TimeSpan.FromMinutes(30), time, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>Runs the check once (also used by tests and manual triggers).</summary>
    public async Task<ReconciliationRunResult> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IReconciliationJobService>().RunAsync(cancellationToken);
    }

    private async Task<TimeSpan> DelayUntilNextRunAsync(TimeOnly runAt)
    {
        await using var scope = scopes.CreateAsyncScope();
        var zone = scope.ServiceProvider.GetRequiredService<IBusinessClock>().TimeZone;
        return NextDelay(time.GetUtcNow().UtcDateTime, zone, runAt);
    }

    /// <summary>Time from <paramref name="utcNow"/> to the next <paramref name="runAt"/> in <paramref name="zone"/>.</summary>
    public static TimeSpan NextDelay(DateTime utcNow, TimeZoneInfo zone, TimeOnly runAt)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone);
        var next = DateOnly.FromDateTime(local).ToDateTime(runAt, DateTimeKind.Unspecified);
        if (next <= local) next = next.AddDays(1);
        var nextUtc = TimeZoneInfo.ConvertTimeToUtc(next, zone);
        var delay = nextUtc - DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        return delay > TimeSpan.Zero ? delay : TimeSpan.FromMinutes(1);
    }
}
