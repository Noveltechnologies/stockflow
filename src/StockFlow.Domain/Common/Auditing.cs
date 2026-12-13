namespace StockFlow.Domain.Common;

/// <summary>Ledger and audit tables: only the Created pair (stamped by the persistence layer).</summary>
public interface ICreationAudited
{
    DateTime CreatedAt { get; set; }
    Guid CreatedBy { get; set; }
}

/// <summary>Standard columns on every other table (stamped by the persistence layer, never by callers).</summary>
public interface IAuditable : ICreationAudited
{
    DateTime? ModifiedAt { get; set; }
    Guid? ModifiedBy { get; set; }
}

/// <summary>Editable table with a SQL Server <c>rowversion</c> concurrency token (BR-GEN-06).</summary>
public interface IHasRowVersion
{
    byte[] RowVersion { get; set; }
}

/// <summary>Base class for entities with the four standard columns.</summary>
public abstract class AuditableEntity : IAuditable
{
    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTime? ModifiedAt { get; set; }
    public Guid? ModifiedBy { get; set; }
}

/// <summary>Base class for editable entities: standard columns plus row version.</summary>
public abstract class VersionedEntity : AuditableEntity, IHasRowVersion
{
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>Master data that is deactivated, never deleted.</summary>
public interface IActivatable
{
    bool IsActive { get; set; }
}

/// <summary>Well-known user ids.</summary>
public static class SystemUser
{
    /// <summary>Used for CreatedBy/ModifiedBy when no user is signed in (seed, background jobs).</summary>
    public static readonly Guid Id = Guid.Empty;
    public const string UserName = "system";
}
