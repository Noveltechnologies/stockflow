using StockFlow.Domain.Workflows;

namespace StockFlow.Application.Common;

/// <summary>Implemented by every document DTO (U1): the actions the current user may take now.</summary>
public interface IHasAllowedActions
{
    IReadOnlyList<string> AllowedActions { get; }
}

/// <summary>
/// Builds a document's <c>allowedActions</c> from status (the domain workflow table), permission, warehouse
/// scope and extra rules such as no self-approval. Pages render buttons only from this list (UI-R3).
/// <code>
/// var actions = AllowedActions.For(PurchaseOrderWorkflow.Instance, po.Status, user, user.CanAccessWarehouse(po.WarehouseId))
///     .Add(DocumentActions.Edit, Permissions.PurchaseOrdersCreate)
///     .Add(DocumentActions.Approve, Permissions.PurchaseOrdersApprove, () => user.UserId != po.CreatedBy &amp;&amp; user.UserId != po.SubmittedBy)
///     .Build();
/// </code>
/// </summary>
public static class AllowedActions
{
    public static AllowedActionsBuilder<TStatus> For<TStatus>(Workflow<TStatus> workflow, TStatus status, ICurrentUser user, bool inScope)
        where TStatus : struct, Enum => new(workflow, status, user, inScope);
}

public sealed class AllowedActionsBuilder<TStatus>(Workflow<TStatus> workflow, TStatus status, ICurrentUser user, bool inScope)
    where TStatus : struct, Enum
{
    private readonly List<string> _actions = [];

    /// <summary>Adds <paramref name="action"/> when the status allows it, the user has the permission, the document is in scope and <paramref name="rule"/> holds.</summary>
    public AllowedActionsBuilder<TStatus> Add(string action, string permission, Func<bool>? rule = null, bool? inScopeOverride = null)
    {
        if (workflow.IsAllowed(status, action) && user.HasPermission(permission) && (inScopeOverride ?? inScope) && (rule?.Invoke() ?? true)
            && !_actions.Contains(action))
            _actions.Add(action);
        return this;
    }

    /// <summary>Adds an action that is not in the workflow table (e.g. "pdf") when permission and rule hold.</summary>
    public AllowedActionsBuilder<TStatus> AddExtra(string action, string permission, Func<bool>? rule = null)
    {
        if (user.HasPermission(permission) && inScope && (rule?.Invoke() ?? true) && !_actions.Contains(action)) _actions.Add(action);
        return this;
    }

    public IReadOnlyList<string> Build() => _actions.ToList();
}
