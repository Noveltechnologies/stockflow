using StockFlow.Domain.Common;

namespace StockFlow.Domain.Audit;

/// <summary>audit.AuditLog — insert-only (AUD-03). Written through IAuditWriter in the same transaction (BR-GEN-04).</summary>
public class AuditLog : ICreationAudited
{
    public long AuditLogId { get; set; }
    public DateTime OccurredAt { get; set; }
    /// <summary>Null for a failed sign-in of an unknown user.</summary>
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? ChangesJson { get; set; }
    public string? IpAddress { get; set; }
    public string CorrelationId { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

/// <summary>Audit action names (03-data-model AuditLog.Action examples, plus sign-out and import).</summary>
public static class AuditActions
{
    public const string Create = "Create";
    public const string Update = "Update";
    public const string Delete = "Delete";
    public const string Activate = "Activate";
    public const string Deactivate = "Deactivate";
    public const string Submit = "Submit";
    public const string AutoApprove = "AutoApprove";
    public const string Approve = "Approve";
    public const string Reject = "Reject";
    public const string Confirm = "Confirm";
    public const string Post = "Post";
    public const string Reverse = "Reverse";
    public const string Dispatch = "Dispatch";
    public const string Receive = "Receive";
    public const string AcknowledgeVariance = "AcknowledgeVariance";
    public const string Cancel = "Cancel";
    public const string Close = "Close";
    public const string SignIn = "SignIn";
    public const string SignInFailed = "SignInFailed";
    public const string SignOut = "SignOut";
    public const string PasswordReset = "PasswordReset";
    public const string PasswordChange = "PasswordChange";
    public const string MfaChange = "MfaChange";
    public const string RoleChange = "RoleChange";
    public const string PermissionChange = "PermissionChange";
    public const string WarehouseAccessChange = "WarehouseAccessChange";
    public const string SettingChange = "SettingChange";
    public const string Import = "Import";
}
