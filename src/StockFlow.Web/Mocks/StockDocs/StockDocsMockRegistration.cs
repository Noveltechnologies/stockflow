using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Common;
using StockFlow.Application.Transfers.Contracts;

namespace StockFlow.Web.Mocks.StockDocs;

/// <summary>
/// Switches on the in-memory stock adjustment and transfer services (UI-R1) when the setting
/// <c>StockFlow:UseMockServices</c> is true and no real implementation of the interface is registered yet.
/// Call it in Program.cs after <c>AddApplication()</c>, next to the other mock registration:
/// <code>builder.Services.AddStockDocsMocksIfMissing(builder.Configuration);</code>
/// Like real services, pages get an <see cref="OperationProxy"/>: each call runs in its own scope as the caller.
/// </summary>
public static class StockDocsMockRegistration
{
    public const string SettingKey = "StockFlow:UseMockServices";

    public static IServiceCollection AddStockDocsMocksIfMissing(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue(SettingKey, false)) return services;

        var adjustments = AddIfMissing<IStockAdjustmentService, MockStockAdjustmentService>(services);
        var transfers = AddIfMissing<IStockTransferService, MockStockTransferService>(services);
        if (adjustments || transfers)
        {
            if (!services.Any(d => d.ServiceType == typeof(MockStockDocsStore)))
                services.AddSingleton<MockStockDocsStore>();
        }
        return services;
    }

    private static bool AddIfMissing<TContract, TMock>(IServiceCollection services)
        where TContract : class
        where TMock : class, TContract
    {
        if (services.Any(d => d.ServiceType == typeof(TContract))) return false;
        services.AddScoped<TMock>();
        services.AddScoped<TContract>(sp => sp.GetRequiredService<OperationScopeMarker>().IsActive
            ? sp.GetRequiredService<TMock>()
            : (TContract)OperationProxy.Create(typeof(TContract), typeof(TMock), sp));
        return true;
    }
}
