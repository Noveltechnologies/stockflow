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
    /// IFooService + FooService and need no DI edits.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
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
            foreach (var contract in type.GetInterfaces().Where(i => i.Namespace?.StartsWith("StockFlow.Application", StringComparison.Ordinal) == true))
                services.AddScoped(contract, type);
        }
        return services;
    }
}
