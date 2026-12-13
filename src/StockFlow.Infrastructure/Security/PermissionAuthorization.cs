using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using StockFlow.Application.Security;

namespace StockFlow.Infrastructure.Security;

/// <summary>Requirement: the user holds <see cref="Permission"/> (via roles in RolePermission).</summary>
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

/// <summary>
/// Dynamic policies: any permission name from <see cref="Permissions"/> is a policy, so controllers use
/// <c>[HasPermission(Permissions.X)]</c> and pages <c>@attribute [Authorize(Policy = Permissions.X)]</c>.
/// </summary>
public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public const string PermissionClaimType = "permission";

    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (Permissions.IsKnown(policyName))
            return new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(policyName), Identity.MfaEnrolledRequirement.Instance).Build();
        return await base.GetPolicyAsync(policyName);
    }
}

/// <summary>Grants a PermissionRequirement when the user's roles carry the permission (or a "permission" claim does).</summary>
public sealed class PermissionAuthorizationHandler(IUserAccessService access) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return;
        if (context.User.HasClaim(PermissionPolicyProvider.PermissionClaimType, requirement.Permission))
        {
            context.Succeed(requirement);
            return;
        }
        if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return;
        var user = await access.GetAsync(userId);
        if (user.IsActive && user.Permissions.Contains(requirement.Permission)) context.Succeed(requirement);
    }
}
