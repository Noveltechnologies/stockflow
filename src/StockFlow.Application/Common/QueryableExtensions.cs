using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Common;

public static class QueryableExtensions
{
    /// <summary>
    /// Sorts by a property name from the request ("name" ascending, "-name" descending), case-insensitive.
    /// Only public scalar properties of <typeparamref name="T"/> are accepted; an unknown field → 400 validation_failed.
    /// When <paramref name="sort"/> is empty, <paramref name="defaultSort"/> is used.
    /// </summary>
    public static IQueryable<T> ApplySort<T>(this IQueryable<T> query, string? sort, string? defaultSort = null)
    {
        var spec = string.IsNullOrWhiteSpace(sort) ? defaultSort : sort;
        if (string.IsNullOrWhiteSpace(spec)) return query;

        IOrderedQueryable<T>? ordered = null;
        foreach (var part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var descending = part.StartsWith('-');
            var name = part.TrimStart('-', '+');
            var property = typeof(T).GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (property is null || !IsSortable(property.PropertyType))
                throw AppException.Validation("sort", $"Can't sort by '{name}'.");

            var parameter = Expression.Parameter(typeof(T), "x");
            var body = Expression.Property(parameter, property);
            var lambda = Expression.Lambda(body, parameter);
            var method = (ordered is null, descending) switch
            {
                (true, false) => nameof(Queryable.OrderBy),
                (true, true) => nameof(Queryable.OrderByDescending),
                (false, false) => nameof(Queryable.ThenBy),
                (false, true) => nameof(Queryable.ThenByDescending),
            };
            var source = ordered ?? query;
            var call = Expression.Call(typeof(Queryable), method, [typeof(T), property.PropertyType], source.Expression, Expression.Quote(lambda));
            ordered = (IOrderedQueryable<T>)source.Provider.CreateQuery<T>(call);
        }
        return ordered ?? query;
    }

    private static bool IsSortable(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime)
               || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(DateTimeOffset) || t == typeof(Guid);
    }

    /// <summary>Sorts (see <see cref="ApplySort{T}"/>), counts and returns one page.</summary>
    public static async Task<PagedResult<T>> ToPagedResultAsync<T>(this IQueryable<T> query, PageRequest request,
        string? defaultSort = null, CancellationToken cancellationToken = default)
    {
        var total = await query.CountAsync(cancellationToken);
        var items = await query.ApplySort(request.Sort, defaultSort)
            .Skip(request.Skip).Take(request.SafePageSize)
            .ToListAsync(cancellationToken);
        return new PagedResult<T>(items, request.SafePage, request.SafePageSize, total);
    }

    /// <summary>
    /// Warehouse scope filter (BR-GEN-09): all rows for users with all-warehouse roles, otherwise only rows whose
    /// warehouse is in UserWarehouseAccess. Unauthenticated users see nothing.
    /// </summary>
    public static IQueryable<T> InScope<T>(this IQueryable<T> query, ICurrentUser user, Expression<Func<T, int>> warehouseId)
    {
        if (!user.IsAuthenticated) return query.Where(_ => false);
        if (user.HasAllWarehouses) return query;
        var ids = user.WarehouseIds.ToList();
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(int)],
            Expression.Constant(ids), warehouseId.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(contains, warehouseId.Parameters));
    }

    /// <summary>Scope filter for documents with two warehouses (transfers): visible when either is in scope.</summary>
    public static IQueryable<T> InScopeAny<T>(this IQueryable<T> query, ICurrentUser user,
        Expression<Func<T, int>> first, Expression<Func<T, int>> second)
    {
        if (!user.IsAuthenticated) return query.Where(_ => false);
        if (user.HasAllWarehouses) return query;
        var ids = Expression.Constant(user.WarehouseIds.ToList());
        var parameter = first.Parameters[0];
        var secondBody = new ReplaceParameter(second.Parameters[0], parameter).Visit(second.Body)!;
        var body = Expression.OrElse(
            Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(int)], ids, first.Body),
            Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(int)], ids, secondBody));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    /// <summary>Loads one entity or throws not_found (404).</summary>
    public static async Task<T> FirstOrNotFoundAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken = default)
        => await query.FirstOrDefaultAsync(cancellationToken) ?? throw AppException.NotFound();

    /// <summary>
    /// Sets the row version the client sent as the original value so SaveChanges detects a stale update (409, BR-GEN-06).
    /// </summary>
    public static void SetOriginalRowVersion<T>(this Abstractions.IStockFlowDbContext db, T entity, byte[]? rowVersion)
        where T : class, IHasRowVersion
    {
        if (rowVersion is null || rowVersion.Length == 0) throw AppException.Validation("rowVersion", "rowVersion is required.");
        db.Entry(entity).Property(e => e.RowVersion).OriginalValue = rowVersion;
    }

    private sealed class ReplaceParameter(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
