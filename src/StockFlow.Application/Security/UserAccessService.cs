using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;

namespace StockFlow.Application.Security;

/// <summary>Everything authorization needs to know about a user, loaded from the database.</summary>
public sealed record UserAccess(
    Guid UserId,
    string UserName,
    string FullName,
    string? Email,
    bool IsActive,
    IReadOnlyList<string> Roles,
    IReadOnlySet<string> Permissions,
    bool HasAllWarehouses,
    IReadOnlySet<int> WarehouseIds)
{
    public static readonly UserAccess None = new(Guid.Empty, "", "", null, false, [], new HashSet<string>(), false, new HashSet<int>());
}

/// <summary>
/// Loads roles, permissions (union over roles) and warehouse scope of a user. Cached process-wide for 5 minutes
/// (the same interval as security-stamp validation). Call <see cref="Invalidate"/> after changing a user's roles,
/// warehouses, active flag or a role's permissions so the change applies at once.
/// </summary>
public interface IUserAccessService
{
    UserAccess Get(Guid userId);
    Task<UserAccess> GetAsync(Guid userId, CancellationToken cancellationToken = default);
    void Invalidate(Guid userId);
    void InvalidateAll();
}

/// <summary>Process-wide cache behind <see cref="IUserAccessService"/>.</summary>
public sealed class UserAccessCache
{
    private readonly ConcurrentDictionary<Guid, (UserAccess Access, DateTimeOffset LoadedAt)> _entries = new();

    internal bool TryGet(Guid userId, DateTimeOffset now, out UserAccess access)
    {
        if (_entries.TryGetValue(userId, out var entry) && now - entry.LoadedAt < UserAccessService.CacheDuration)
        {
            access = entry.Access;
            return true;
        }
        access = UserAccess.None;
        return false;
    }

    internal void Set(Guid userId, UserAccess access, DateTimeOffset now) => _entries[userId] = (access, now);

    internal void Remove(Guid userId) => _entries.TryRemove(userId, out _);

    internal void Clear() => _entries.Clear();
}

/// <summary>
/// Runs in the caller's scope (it backs ICurrentUser) but loads through a private DI scope, so it never shares a
/// DbContext with whatever else the caller is doing.
/// </summary>
[CallerScope]
public sealed class UserAccessService(IServiceScopeFactory scopes, UserAccessCache cache, TimeProvider clock) : IUserAccessService
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    public void Invalidate(Guid userId) => cache.Remove(userId);

    public void InvalidateAll() => cache.Clear();

    public UserAccess Get(Guid userId)
    {
        if (TryCached(userId, out var cached)) return cached;
        // Synchronous load: ICurrentUser exposes synchronous members; runs at most once per user per 5 minutes.
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IStockFlowDbContext>();
        var user = db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.UserName, u.FullName, u.Email, u.IsActive }).FirstOrDefault();
        if (user is null) return Store(userId, UserAccess.None);
        var roles = RoleQuery(db, userId).ToList();
        var permissions = PermissionQuery(db, userId).ToList();
        var warehouses = WarehouseQuery(db, userId).ToList();
        return Store(userId, Build(user.Id, user.UserName, user.FullName, user.Email, user.IsActive, roles, permissions, warehouses));
    }

    public async Task<UserAccess> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (TryCached(userId, out var cached)) return cached;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IStockFlowDbContext>();
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.UserName, u.FullName, u.Email, u.IsActive }).FirstOrDefaultAsync(cancellationToken);
        if (user is null) return Store(userId, UserAccess.None);
        var roles = await RoleQuery(db, userId).ToListAsync(cancellationToken);
        var permissions = await PermissionQuery(db, userId).ToListAsync(cancellationToken);
        var warehouses = await WarehouseQuery(db, userId).ToListAsync(cancellationToken);
        return Store(userId, Build(user.Id, user.UserName, user.FullName, user.Email, user.IsActive, roles, permissions, warehouses));
    }

    private static IQueryable<string> RoleQuery(IStockFlowDbContext db, Guid userId) =>
        from ur in db.UserRoles
        join r in db.Roles on ur.RoleId equals r.Id
        where ur.UserId == userId
        select r.Name!;

    private static IQueryable<string> PermissionQuery(IStockFlowDbContext db, Guid userId) =>
        (from ur in db.UserRoles
         join rp in db.RolePermissions on ur.RoleId equals rp.RoleId
         where ur.UserId == userId
         select rp.Permission).Distinct();

    private static IQueryable<int> WarehouseQuery(IStockFlowDbContext db, Guid userId) =>
        db.UserWarehouseAccesses.Where(a => a.UserId == userId).Select(a => a.WarehouseId);

    private static UserAccess Build(Guid id, string? userName, string fullName, string? email, bool isActive,
        List<string> roles, List<string> permissions, List<int> warehouses)
    {
        // Inactive users have no rights even if a session survives until the next stamp validation.
        if (!isActive) return UserAccess.None with { UserId = id, UserName = userName ?? "", FullName = fullName, Email = email };
        return new UserAccess(id, userName ?? "", fullName, email, true, roles.OrderBy(r => r).ToList(),
            new HashSet<string>(permissions, StringComparer.Ordinal),
            roles.Any(Roles.AllWarehouseRoles.Contains),
            new HashSet<int>(warehouses));
    }

    private bool TryCached(Guid userId, out UserAccess access) => cache.TryGet(userId, clock.GetUtcNow(), out access);

    private UserAccess Store(Guid userId, UserAccess access)
    {
        cache.Set(userId, access, clock.GetUtcNow());
        return access;
    }
}
