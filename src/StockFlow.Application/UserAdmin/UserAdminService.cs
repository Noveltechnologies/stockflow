using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Account;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Application.Lookups;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Identity;

namespace StockFlow.Application.UserAdmin;

public sealed record UserListItemDto(
    Guid Id, string FullName, string Email, IReadOnlyList<string> Roles, bool HasAllWarehouses, int WarehouseCount,
    IReadOnlyList<string> Warehouses, bool IsActive, DateTime? LastSignInAt);

public sealed record UserDto(
    Guid Id, string FullName, string Email, bool IsActive, IReadOnlyList<Guid> RoleIds, IReadOnlyList<string> Roles,
    IReadOnlyList<int> WarehouseIds, DateTime? LastSignInAt, bool TwoFactorEnabled, DateTime CreatedAt, bool IsCurrentUser,
    byte[] RowVersion);

/// <summary>POST /users and PUT /users/{id}. Email is used on create only (read-only afterwards).</summary>
public sealed record UserSaveRequest(
    string FullName, string Email, IReadOnlyList<Guid> RoleIds, IReadOnlyList<int>? WarehouseIds, bool IsActive = true, byte[]? RowVersion = null);

public sealed record UserRolesRequest(IReadOnlyList<Guid> RoleIds, byte[]? RowVersion);

public sealed record UserWarehousesRequest(IReadOnlyList<int> WarehouseIds, byte[]? RowVersion);

public sealed record RowVersionRequest(byte[]? RowVersion);

public sealed class UserFilter
{
    public Guid? RoleId { get; init; }
    /// <summary>"active" or "inactive".</summary>
    public string? Status { get; init; }
}

public sealed record RoleRefDto(Guid Id, string Name, string? Description, bool AllWarehouses);

public sealed record UserFormOptionsDto(IReadOnlyList<RoleRefDto> Roles, IReadOnlyList<WarehouseRefDto> Warehouses);

/// <summary>
/// User administration (S-42/S-43, M2-06, SEC-05). Role, warehouse and active changes rotate the security stamp
/// (other sessions end within 5 minutes) and invalidate the access cache (rights change at once).
/// </summary>
public interface IUserAdminService
{
    Task<PagedResult<UserListItemDto>> ListAsync(UserFilter filter, PageRequest page, CancellationToken cancellationToken = default);
    Task<UserDto> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<UserFormOptionsDto> GetFormOptionsAsync(CancellationToken cancellationToken = default);
    Task<UserDto> CreateAsync(UserSaveRequest request, CancellationToken cancellationToken = default);
    Task<UserDto> UpdateAsync(Guid id, UserSaveRequest request, CancellationToken cancellationToken = default);
    Task<UserDto> SetRolesAsync(Guid id, UserRolesRequest request, CancellationToken cancellationToken = default);
    Task<UserDto> SetWarehousesAsync(Guid id, UserWarehousesRequest request, CancellationToken cancellationToken = default);
    Task<UserDto> ActivateAsync(Guid id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<UserDto> DeactivateAsync(Guid id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task SendPasswordResetAsync(Guid id, CancellationToken cancellationToken = default);

    public const string CannotDeactivateSelfMessage = "You can't deactivate your own account.";
    public const string LastAdministratorMessage = "At least one active System Administrator must remain.";
}

public sealed class UserAdminService(
    IStockFlowDbContext db,
    UserManager<ApplicationUser> users,
    ICurrentUser currentUser,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IUserAccessService access,
    IEmailSender email,
    IPublicUrlProvider urls,
    ISettingsService settings) : IUserAdminService
{
    private const string EntityType = "ApplicationUser";

    private static readonly HashSet<string> UserSortFields = new(["fullName", "email", "isActive", "lastSignInAt"], StringComparer.OrdinalIgnoreCase);

    private sealed record Row(Guid Id, string FullName, string Email, bool IsActive, DateTime? LastSignInAt);

    public async Task<PagedResult<UserListItemDto>> ListAsync(UserFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var query = db.Users.AsNoTracking().AsQueryable();
        if (page.SearchTerm is { } term) query = query.Where(u => u.FullName.Contains(term) || u.Email!.Contains(term));
        if (filter.RoleId is { } roleId) query = query.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == roleId));
        if (string.Equals(filter.Status, "active", StringComparison.OrdinalIgnoreCase)) query = query.Where(u => u.IsActive);
        else if (string.Equals(filter.Status, "inactive", StringComparison.OrdinalIgnoreCase)) query = query.Where(u => !u.IsActive);

        // Sort on the entity (FullName, Email, IsActive, LastSignInAt), then project: EF can't order by a constructor projection.
        if (page.Sort is { Length: > 0 } sort && !UserSortFields.Contains(sort.TrimStart('-', '+')))
            throw AppException.Validation("sort", $"Can't sort by '{sort.TrimStart('-', '+')}'.");
        var total = await query.CountAsync(cancellationToken);
        var pageRows = await query.ApplySort(page.Sort, "fullName").Skip(page.Skip).Take(page.SafePageSize)
            .Select(u => new Row(u.Id, u.FullName, u.Email!, u.IsActive, u.LastSignInAt)).ToListAsync(cancellationToken);
        var rows = new PagedResult<Row>(pageRows, page.SafePage, page.SafePageSize, total);
        var ids = rows.Items.Select(r => r.Id).ToList();
        var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ids.Contains(ur.UserId) select new { ur.UserId, r.Name })
            .ToListAsync(cancellationToken);
        var warehouses = await db.UserWarehouseAccesses.AsNoTracking().Where(a => ids.Contains(a.UserId))
            .Select(a => new { a.UserId, a.Warehouse!.Name }).ToListAsync(cancellationToken);
        return rows.Map(r =>
        {
            var roleNames = roles.Where(x => x.UserId == r.Id).Select(x => x.Name!).OrderBy(n => n).ToList();
            var allWarehouses = roleNames.Any(Security.Roles.AllWarehouseRoles.Contains);
            var whs = allWarehouses ? [] : warehouses.Where(x => x.UserId == r.Id).Select(x => x.Name).OrderBy(n => n).ToList();
            return new UserListItemDto(r.Id, r.FullName, r.Email, roleNames, allWarehouses, whs.Count, whs, r.IsActive, r.LastSignInAt);
        });
    }

    public async Task<UserDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == id).FirstOrNotFoundAsync(cancellationToken);
        return await ToDtoAsync(user, cancellationToken);
    }

    public async Task<UserFormOptionsDto> GetFormOptionsAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var roles = await db.Roles.AsNoTracking().Select(r => new { r.Id, r.Name, r.Description }).ToListAsync(cancellationToken);
        var order = Security.Roles.Definitions.Select(d => d.Id).ToList();
        var roleDtos = roles
            .OrderBy(r => order.IndexOf(r.Id) is var i && i < 0 ? int.MaxValue : i).ThenBy(r => r.Name)
            .Select(r => new RoleRefDto(r.Id, r.Name!, r.Description, Security.Roles.AllWarehouseRoles.Contains(r.Name!)))
            .ToList();
        var warehouses = await db.Warehouses.AsNoTracking().Where(w => w.IsActive).OrderBy(w => w.Name)
            .Select(w => new WarehouseRefDto(w.WarehouseId, w.Code, w.Name)).ToListAsync(cancellationToken);
        return new UserFormOptionsDto(roleDtos, warehouses);
    }

    public async Task<UserDto> CreateAsync(UserSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var address = (request.Email ?? "").Trim();
        var v = new ValidationBuilder().Required(request.FullName, "fullName", "Full name", 150).Required(address, "email", "Email", 256);
        if (address.Length > 0 && (!System.Net.Mail.MailAddress.TryCreate(address, out var parsed) || parsed.Address != address))
            v.Add("email", "Enter a valid email address.");
        var (roleNames, warehouseIds) = await ValidateAssignmentsAsync(v, request.RoleIds, request.WarehouseIds, cancellationToken);
        if (address.Length > 0 && await db.Users.AnyAsync(u => u.NormalizedEmail == address.ToUpperInvariant(), cancellationToken))
            v.Add("email", "A user with this email already exists.");
        v.ThrowIfAny();

        var user = new ApplicationUser
        {
            UserName = address, Email = address, EmailConfirmed = true, FullName = request.FullName.Trim(), IsActive = request.IsActive,
        };
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var result = await users.CreateAsync(user);
            if (!result.Succeeded)
                throw AppException.Validation(result.Errors.Select(e => new FieldError(ErrorCodes.ValidationFailed,
                    e.Code.Contains("Email", StringComparison.Ordinal) || e.Code.Contains("UserName", StringComparison.Ordinal) ? "email" : "fullName",
                    e.Code is "DuplicateEmail" or "DuplicateUserName" ? "A user with this email already exists." : e.Description)).ToList());
            foreach (var roleId in request.RoleIds.Distinct()) db.UserRoles.Add(new ApplicationUserRole { UserId = user.Id, RoleId = roleId });
            foreach (var wid in warehouseIds) db.UserWarehouseAccesses.Add(new UserWarehouseAccess { UserId = user.Id, WarehouseId = wid });
            var warehouseCodes = await WarehouseCodesAsync(warehouseIds, ct);
            audit.Write(AuditActions.Create, EntityType, user.Id.ToString(), $"User {user.FullName} created",
                new Dictionary<string, FieldChange>
                {
                    ["FullName"] = new(null, user.FullName),
                    ["Email"] = new(null, user.Email),
                    ["Roles"] = new(null, Join(roleNames)),
                    ["Warehouses"] = new(null, Join(warehouseCodes)),
                    ["IsActive"] = new(null, user.IsActive),
                });
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
        access.Invalidate(user.Id);

        // New users receive a set-password email (S-43). A mail failure must not undo the created user.
        if (user.IsActive) await new PasswordResetMailer(users, email, urls, settings).SendAsync(user, newUser: true, cancellationToken);
        return await GetAsync(user.Id, cancellationToken);
    }

    public async Task<UserDto> UpdateAsync(Guid id, UserSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var user = await db.Users.Where(u => u.Id == id).FirstOrNotFoundAsync(cancellationToken);
        var v = new ValidationBuilder().Required(request.FullName, "fullName", "Full name", 150);
        var (roleNames, warehouseIds) = await ValidateAssignmentsAsync(v, request.RoleIds, request.WarehouseIds, cancellationToken);
        if (!request.IsActive && id == currentUser.UserId) v.Add("isActive", IUserAdminService.CannotDeactivateSelfMessage);
        v.ThrowIfAny();
        SetOriginalStamp(user, request.RowVersion);

        await db.ExecuteInTransactionAsync(async ct =>
        {
            var fullName = request.FullName.Trim();
            if (user.FullName != fullName)
            {
                audit.Write(AuditActions.Update, EntityType, id.ToString(), $"User {fullName} updated",
                    new Dictionary<string, FieldChange> { ["FullName"] = new(user.FullName, fullName) });
                user.FullName = fullName;
            }
            var securityChanged = await ApplyRolesAsync(user, request.RoleIds, roleNames, ct);
            securityChanged |= await ApplyWarehousesAsync(user, warehouseIds, ct);
            securityChanged |= await ApplyActiveAsync(user, request.IsActive, ct);
            if (securityChanged) user.SecurityStamp = NewStamp();
            user.ConcurrencyStamp = NewStamp();
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
        access.Invalidate(id);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<UserDto> SetRolesAsync(Guid id, UserRolesRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var user = await db.Users.Where(u => u.Id == id).FirstOrNotFoundAsync(cancellationToken);
        var current = await db.UserWarehouseAccesses.Where(a => a.UserId == id).Select(a => a.WarehouseId).ToListAsync(cancellationToken);
        var v = new ValidationBuilder();
        var (roleNames, _) = await ValidateAssignmentsAsync(v, request.RoleIds, current, cancellationToken, validateWarehouses: false);
        v.ThrowIfAny();
        SetOriginalStamp(user, request.RowVersion);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            if (await ApplyRolesAsync(user, request.RoleIds, roleNames, ct)) user.SecurityStamp = NewStamp();
            user.ConcurrencyStamp = NewStamp();
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
        access.Invalidate(id);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<UserDto> SetWarehousesAsync(Guid id, UserWarehousesRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var user = await db.Users.Where(u => u.Id == id).FirstOrNotFoundAsync(cancellationToken);
        var roleIds = await db.UserRoles.Where(ur => ur.UserId == id).Select(ur => ur.RoleId).ToListAsync(cancellationToken);
        var v = new ValidationBuilder();
        var (_, warehouseIds) = await ValidateAssignmentsAsync(v, roleIds, request.WarehouseIds, cancellationToken);
        v.ThrowIfAny();
        SetOriginalStamp(user, request.RowVersion);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            if (await ApplyWarehousesAsync(user, warehouseIds, ct)) user.SecurityStamp = NewStamp();
            user.ConcurrencyStamp = NewStamp();
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
        access.Invalidate(id);
        return await GetAsync(id, cancellationToken);
    }

    public Task<UserDto> ActivateAsync(Guid id, byte[]? rowVersion, CancellationToken cancellationToken = default) =>
        SetActiveAsync(id, true, rowVersion, cancellationToken);

    public Task<UserDto> DeactivateAsync(Guid id, byte[]? rowVersion, CancellationToken cancellationToken = default) =>
        SetActiveAsync(id, false, rowVersion, cancellationToken);

    public async Task SendPasswordResetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.UsersManage);
        var user = await db.Users.Where(u => u.Id == id).FirstOrNotFoundAsync(cancellationToken);
        if (!user.IsActive) throw AppException.Validation("isActive", "Activate the user before sending a password-reset email.");
        var hasPassword = await users.HasPasswordAsync(user);
        await new PasswordResetMailer(users, email, urls, settings).SendAsync(user, newUser: !hasPassword, cancellationToken);
        audit.Write(AuditActions.PasswordReset, EntityType, id.ToString(), $"Password-reset email sent to {user.FullName}");
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<UserDto> SetActiveAsync(Guid id, bool active, byte[]? rowVersion, CancellationToken cancellationToken)
    {
        guard.Require(Permissions.UsersManage);
        if (!active && id == currentUser.UserId) throw AppException.Validation("isActive", IUserAdminService.CannotDeactivateSelfMessage);
        var user = await db.Users.Where(u => u.Id == id).FirstOrNotFoundAsync(cancellationToken);
        if (rowVersion is { Length: > 0 }) SetOriginalStamp(user, rowVersion);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            if (await ApplyActiveAsync(user, active, ct)) user.SecurityStamp = NewStamp();
            user.ConcurrencyStamp = NewStamp();
            await db.SaveChangesAsync(ct);
        }, cancellationToken);
        access.Invalidate(id);
        return await GetAsync(id, cancellationToken);
    }

    private async Task<bool> ApplyRolesAsync(ApplicationUser user, IReadOnlyList<Guid> roleIds, IReadOnlyList<string> roleNames, CancellationToken ct)
    {
        var existing = await db.UserRoles.Where(ur => ur.UserId == user.Id).ToListAsync(ct);
        var wanted = roleIds.Distinct().ToHashSet();
        if (existing.Select(e => e.RoleId).ToHashSet().SetEquals(wanted)) return false;
        var beforeNames = await db.Roles.Where(r => existing.Select(e => e.RoleId).Contains(r.Id)).Select(r => r.Name!).ToListAsync(ct);
        if (beforeNames.Contains(Security.Roles.SystemAdministrator) && !roleNames.Contains(Security.Roles.SystemAdministrator) && user.IsActive)
            await EnsureAnotherActiveAdministratorAsync(user.Id, "roleIds", ct);
        foreach (var e in existing.Where(e => !wanted.Contains(e.RoleId))) db.UserRoles.Remove(e);
        foreach (var r in wanted.Where(r => existing.All(e => e.RoleId != r))) db.UserRoles.Add(new ApplicationUserRole { UserId = user.Id, RoleId = r });
        audit.Write(AuditActions.RoleChange, EntityType, user.Id.ToString(), $"Roles of {user.FullName} changed",
            new Dictionary<string, FieldChange> { ["Roles"] = new(Join(beforeNames), Join(roleNames)) });
        return true;
    }

    private async Task<bool> ApplyWarehousesAsync(ApplicationUser user, IReadOnlyList<int> warehouseIds, CancellationToken ct)
    {
        var existing = await db.UserWarehouseAccesses.Where(a => a.UserId == user.Id).ToListAsync(ct);
        var wanted = warehouseIds.ToHashSet();
        if (existing.Select(e => e.WarehouseId).ToHashSet().SetEquals(wanted)) return false;
        var before = await WarehouseCodesAsync(existing.Select(e => e.WarehouseId).ToList(), ct);
        var after = await WarehouseCodesAsync(wanted.ToList(), ct);
        foreach (var e in existing.Where(e => !wanted.Contains(e.WarehouseId))) db.UserWarehouseAccesses.Remove(e);
        foreach (var w in wanted.Where(w => existing.All(e => e.WarehouseId != w))) db.UserWarehouseAccesses.Add(new UserWarehouseAccess { UserId = user.Id, WarehouseId = w });
        audit.Write(AuditActions.WarehouseAccessChange, EntityType, user.Id.ToString(), $"Warehouses of {user.FullName} changed",
            new Dictionary<string, FieldChange> { ["Warehouses"] = new(Join(before), Join(after)) });
        return true;
    }

    private async Task<bool> ApplyActiveAsync(ApplicationUser user, bool active, CancellationToken ct)
    {
        if (user.IsActive == active) return false;
        if (!active)
        {
            if (user.Id == currentUser.UserId) throw AppException.Validation("isActive", IUserAdminService.CannotDeactivateSelfMessage);
            var isAdmin = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                                 where ur.UserId == user.Id && r.Name == Security.Roles.SystemAdministrator select ur).AnyAsync(ct);
            if (isAdmin) await EnsureAnotherActiveAdministratorAsync(user.Id, "isActive", ct);
        }
        user.IsActive = active;
        audit.Write(active ? AuditActions.Activate : AuditActions.Deactivate, EntityType, user.Id.ToString(),
            $"User {user.FullName} {(active ? "activated" : "deactivated")}",
            new Dictionary<string, FieldChange> { ["IsActive"] = new(!active, active) });
        return true;
    }

    private async Task EnsureAnotherActiveAdministratorAsync(Guid exceptUserId, string field, CancellationToken ct)
    {
        var others = await (from ur in db.UserRoles
                            join r in db.Roles on ur.RoleId equals r.Id
                            join u in db.Users on ur.UserId equals u.Id
                            where r.Name == Security.Roles.SystemAdministrator && u.IsActive && u.Id != exceptUserId
                            select u.Id).AnyAsync(ct);
        if (!others) throw AppException.Validation(field, IUserAdminService.LastAdministratorMessage);
    }

    /// <summary>Roles: at least one known role. Warehouses: active ones, kept only when a scoped role is chosen.</summary>
    private async Task<(IReadOnlyList<string> RoleNames, IReadOnlyList<int> WarehouseIds)> ValidateAssignmentsAsync(
        ValidationBuilder v, IReadOnlyList<Guid>? roleIds, IReadOnlyList<int>? warehouseIds, CancellationToken ct, bool validateWarehouses = true)
    {
        var ids = (roleIds ?? []).Distinct().ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => r.Name!).ToListAsync(ct);
        if (ids.Count == 0) v.Add("roleIds", "Choose at least one role.");
        else if (roles.Count != ids.Count) v.Add("roleIds", "One of the roles doesn't exist.");
        var scoped = roles.Any(r => !Security.Roles.AllWarehouseRoles.Contains(r));
        var wids = scoped ? (warehouseIds ?? []).Distinct().ToList() : [];
        if (scoped && wids.Count == 0) v.Add("warehouseIds", "Choose at least one warehouse for this role.");
        if (validateWarehouses && wids.Count > 0)
        {
            var known = await db.Warehouses.AsNoTracking().Where(w => wids.Contains(w.WarehouseId)).Select(w => new { w.WarehouseId, w.IsActive }).ToListAsync(ct);
            if (known.Count != wids.Count) v.Add("warehouseIds", "One of the warehouses doesn't exist.");
            // Keeping an already assigned (now inactive) warehouse is allowed; adding an inactive one is not.
        }
        return (roles.OrderBy(r => r).ToList(), wids);
    }

    private async Task<List<string>> WarehouseCodesAsync(IReadOnlyCollection<int> ids, CancellationToken ct) =>
        ids.Count == 0 ? [] : await db.Warehouses.AsNoTracking().Where(w => ids.Contains(w.WarehouseId)).OrderBy(w => w.Code).Select(w => w.Code).ToListAsync(ct);

    private async Task<UserDto> ToDtoAsync(ApplicationUser user, CancellationToken ct)
    {
        var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == user.Id select new { r.Id, r.Name })
            .ToListAsync(ct);
        var warehouseIds = await db.UserWarehouseAccesses.AsNoTracking().Where(a => a.UserId == user.Id).Select(a => a.WarehouseId).ToListAsync(ct);
        return new UserDto(user.Id, user.FullName, user.Email ?? "", user.IsActive, roles.Select(r => r.Id).ToList(),
            roles.Select(r => r.Name!).OrderBy(n => n).ToList(), warehouseIds, user.LastSignInAt, user.TwoFactorEnabled, user.CreatedAt,
            user.Id == currentUser.UserId, Encoding.UTF8.GetBytes(user.ConcurrencyStamp ?? ""));
    }

    /// <summary>The user's ConcurrencyStamp is the row version (Identity's concurrency token): stale → 409 version_conflict.</summary>
    private void SetOriginalStamp(ApplicationUser user, byte[]? rowVersion)
    {
        if (rowVersion is null || rowVersion.Length == 0) throw AppException.Validation("rowVersion", "rowVersion is required.");
        var stamp = Encoding.UTF8.GetString(rowVersion);
        if (stamp != user.ConcurrencyStamp) throw AppException.VersionConflict();
        db.Entry(user).Property(u => u.ConcurrencyStamp).OriginalValue = stamp;
    }

    private static string NewStamp() => Guid.NewGuid().ToString("N").ToUpperInvariant();

    private static string? Join(IEnumerable<string> values) => values.Any() ? string.Join(", ", values.OrderBy(x => x)) : null;
}
