using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.Application;

public static class DependencyInjection
{
    /// <summary>
    /// Registers Application services. By convention every non-abstract class whose name ends in "Service" is
    /// registered as Scoped against each of its StockFlow.Application.* interfaces — feature modules just add
    /// IFooService + FooService and need no DI edits. Resolved outside an operation (by a component or controller)
    /// the interface is an <see cref="OperationProxy"/>: each call gets its own scope and DbContext.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<OperationScopeMarker>();
        services.AddSingleton<UserAccessCache>();
        services.AddConventionalServices(typeof(DependencyInjection).Assembly);
        services.AddScoped<IAuthorizationGuard, AuthorizationGuard>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IBusinessClock, BusinessClock>();
        return services;
    }

    public static IServiceCollection AddConventionalServices(this IServiceCollection services, Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition || !type.Name.EndsWith("Service", StringComparison.Ordinal))
                continue;
            var contracts = type.GetInterfaces().Where(i => i.Namespace?.StartsWith("StockFlow.Application", StringComparison.Ordinal) == true).ToList();
            if (contracts.Count == 0) continue;
            if (type.GetCustomAttribute<CallerScopeAttribute>() is not null)
            {
                foreach (var contract in contracts) services.AddScoped(contract, type);
                continue;
            }
            services.AddScoped(type);
            var implementation = type;
            foreach (var contract in contracts)
                services.AddScoped(contract, sp => sp.GetRequiredService<OperationScopeMarker>().IsActive
                    ? sp.GetRequiredService(implementation)
                    : OperationProxy.Create(contract, implementation, sp));
        }
        return services;
    }
}
