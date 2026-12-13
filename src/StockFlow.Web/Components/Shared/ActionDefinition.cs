using StockFlow.Domain.Workflows;

namespace StockFlow.Web.Components.Shared;

/// <summary>A button the ActionBar can render for an allowed action.</summary>
public sealed record ActionDefinition(string Name, string Label, bool Destructive = false)
{
    /// <summary>Default order and labels for workflow actions.</summary>
    public static readonly IReadOnlyList<ActionDefinition> Defaults =
    [
        new(DocumentActions.Submit, "Submit"),
        new(DocumentActions.Approve, "Approve"),
        new(DocumentActions.Confirm, "Confirm"),
        new(DocumentActions.Post, "Post"),
        new(DocumentActions.Dispatch, "Dispatch"),
        new(DocumentActions.Receive, "Receive"),
        new(DocumentActions.AcknowledgeVariance, "Acknowledge variance"),
        new(DocumentActions.CreateReceipt, "Receive goods"),
        new(DocumentActions.CreateDispatch, "Dispatch goods"),
        new(DocumentActions.Edit, "Edit"),
        new(DocumentActions.Close, "Short-close"),
        new(DocumentActions.Reject, "Reject", Destructive: true),
        new(DocumentActions.Reverse, "Reverse", Destructive: true),
        new(DocumentActions.Cancel, "Cancel", Destructive: true),
        new(DocumentActions.Delete, "Delete", Destructive: true),
    ];
}
