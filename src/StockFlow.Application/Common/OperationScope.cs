using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;

namespace StockFlow.Application.Common;

/// <summary>Marks a DI scope created for one service operation (see <see cref="OperationProxy"/>).</summary>
public sealed class OperationScopeMarker
{
    public bool IsActive { get; internal set; }
}

/// <summary>Reads and sets the principal of the current scope (implemented by Infrastructure's CurrentUser).</summary>
public interface IPrincipalAccessor
{
    ClaimsPrincipal? Principal { get; }

    void Impersonate(ClaimsPrincipal principal);
}

/// <summary>
/// The service runs in the caller's scope instead of an operation scope (e.g. per-request caches). Use only for
/// infrastructure-like services that never share a DbContext operation with others.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class CallerScopeAttribute : Attribute;

/// <summary>
/// Runs every call to an Application service interface in its own DI scope — its own DbContext — when called
/// from outside a service (a Blazor component, a controller). Blazor Server shares one DI scope per circuit, so
/// two components loading at the same time would otherwise use one DbContext concurrently. Inside the operation
/// scope the real implementation and all its dependencies (audit writer, numbering, other services) share one
/// DbContext and transaction, exactly as in an ordinary request. The caller's principal is copied into the new scope.
/// </summary>
public class OperationProxy : DispatchProxy
{
    private static readonly MethodInfo AwaitGenericMethod =
        typeof(OperationProxy).GetMethod(nameof(AwaitResultAndDispose), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly ConcurrentDictionary<Type, MethodInfo> AwaitMethods = new();

    private IServiceProvider _caller = default!;
    private Type _implementation = default!;

    public static object Create(Type contract, Type implementation, IServiceProvider caller)
    {
        var proxy = (OperationProxy)DispatchProxy.Create(contract, typeof(OperationProxy));
        proxy._caller = caller;
        proxy._implementation = implementation;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var scope = _caller.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        object? result;
        try
        {
            scope.ServiceProvider.GetRequiredService<OperationScopeMarker>().IsActive = true;
            if (_caller.GetService<IPrincipalAccessor>()?.Principal is { } principal)
                scope.ServiceProvider.GetService<IPrincipalAccessor>()?.Impersonate(principal);
            var target = scope.ServiceProvider.GetRequiredService(_implementation);
            result = targetMethod.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            scope.Dispose();
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
        catch
        {
            scope.Dispose();
            throw;
        }

        if (result is not Task task)
        {
            scope.Dispose();
            return result;
        }
        var returnType = targetMethod.ReturnType;
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var method = AwaitMethods.GetOrAdd(returnType.GetGenericArguments()[0], t => AwaitGenericMethod.MakeGenericMethod(t));
            return method.Invoke(null, [task, scope]);
        }
        return AwaitAndDispose(task, scope);
    }

    private static async Task<T> AwaitResultAndDispose<T>(Task<T> task, AsyncServiceScope scope)
    {
        try { return await task.ConfigureAwait(true); }
        finally { await scope.DisposeAsync(); }
    }

    private static async Task AwaitAndDispose(Task task, AsyncServiceScope scope)
    {
        try { await task.ConfigureAwait(true); }
        finally { await scope.DisposeAsync(); }
    }
}
