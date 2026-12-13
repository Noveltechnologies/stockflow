using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;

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

/// <summary>Loads roles, permissions (union over roles) and warehouse scope of a user. Cached per DI scope for 5 minutes.</summary>
public interface IUserAccessService
{
    UserAccess Get(Guid userId);
    Task<UserAccess> GetAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class UserAccessService(IStockFlowDbContext db, TimeProvider clock) : IUserAccessService
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
    private readonly Dictionary<Guid, (UserAccess Access, DateTimeOffset LoadedAt)> _cache = [];
    private readonly Lock _lock = new();

    public UserAccess Get(Guid userId)
    {
        if (TryCached(userId, out var cached)) return cached;
        // Synchronous load: ICurrentUser exposes synchronous members; this runs at most once per scope per 5 minutes.
        var user = db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.UserName, u.FullName, u.Email, u.IsActive }).FirstOrDefault();
        if (user is null) return Store(userId, UserAccess.None);
        var roles = RoleQuery(userId).ToList();
        var permissions = PermissionQuery(userId).ToList();
        var warehouses = WarehouseQuery(userId).ToList();
        return Store(userId, Build(user.Id, user.UserName, user.FullName, user.Email, user.IsActive, roles, permissions, warehouses));
    }

    public async Task<UserAccess> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (TryCached(userId, out var cached)) return cached;
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.UserName, u.FullName, u.Email, u.IsActive }).FirstOrDefaultAsync(cancellationToken);
        if (user is null) return Store(userId, UserAccess.None);
        var roles = await RoleQuery(userId).ToListAsync(cancellationToken);
        var permissions = await PermissionQuery(userId).ToListAsync(cancellationToken);
        var warehouses = await WarehouseQuery(userId).ToListAsync(cancellationToken);
        return Store(userId, Build(user.Id, user.UserName, user.FullName, user.Email, user.IsActive, roles, permissions, warehouses));
    }

    private IQueryable<string> RoleQuery(Guid userId) =>
        from ur in db.UserRoles
        join r in db.Roles on ur.RoleId equals r.Id
        where ur.UserId == userId
        select r.Name!;

    private IQueryable<string> PermissionQuery(Guid userId) =>
        (from ur in db.UserRoles
         join rp in db.RolePermissions on ur.RoleId equals rp.RoleId
         where ur.UserId == userId
         select rp.Permission).Distinct();

    private IQueryable<int> WarehouseQuery(Guid userId) =>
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

    private bool TryCached(Guid userId, out UserAccess access)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(userId, out var entry) && clock.GetUtcNow() - entry.LoadedAt < CacheDuration)
            {
                access = entry.Access;
                return true;
            }
        }
        access = UserAccess.None;
        return false;
    }

    private UserAccess Store(Guid userId, UserAccess access)
    {
        lock (_lock) _cache[userId] = (access, clock.GetUtcNow());
        return access;
    }
}
