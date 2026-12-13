using Microsoft.AspNetCore.Identity;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Identity;

/// <summary>identity.ApplicationUser — ASP.NET Core Identity user with Guid key (03-data-model).</summary>
public class ApplicationUser : IdentityUser<Guid>, IAuditable
{
    public string FullName { get; set; } = "";
    /// <summary>Inactive users cannot sign in.</summary>
    public bool IsActive { get; set; } = true;
    public DateTime? LastSignInAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime? ModifiedAt { get; set; }
    public Guid? ModifiedBy { get; set; }
}

/// <summary>identity.ApplicationRole — six seeded roles; contents in identity.RolePermission.</summary>
public class ApplicationRole : IdentityRole<Guid>, IAuditable
{
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime? ModifiedAt { get; set; }
    public Guid? ModifiedBy { get; set; }
}

/// <summary>identity.UserRole — Identity's user-role link, PK (UserId, RoleId).</summary>
public class ApplicationUserRole : IdentityUserRole<Guid>, IAuditable
{
    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime? ModifiedAt { get; set; }
    public Guid? ModifiedBy { get; set; }
}
