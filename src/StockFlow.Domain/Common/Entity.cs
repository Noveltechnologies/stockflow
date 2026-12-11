namespace StockFlow.Domain.Common;

/// <summary>Base type for all persisted domain entities.</summary>
public abstract class Entity
{
    public int Id { get; protected set; }
}

/// <summary>
/// Entity with UTC creation/modification metadata. Values are set by the persistence layer,
/// never by callers, so timestamps and user attribution cannot be forged from the client.
/// </summary>
public abstract class AuditableEntity : Entity
{
    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? ModifiedAtUtc { get; set; }
    public string? ModifiedBy { get; set; }
}
