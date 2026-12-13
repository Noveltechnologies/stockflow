using StockFlow.Web.Services;

namespace StockFlow.Web.Components.Pages.MasterData.Common;

/// <summary>Server validation messages per field (camelCase paths) for the master-data forms.</summary>
public sealed class FormErrors
{
    private IReadOnlyDictionary<string, string[]> _fields = new Dictionary<string, string[]>();

    /// <summary>Summary at the top of the form after a failed save.</summary>
    public string? Summary { get; private set; }

    public bool Has(string field) => _fields.ContainsKey(field);

    public string? For(string field) => _fields.TryGetValue(field, out var m) ? string.Join(" ", m) : null;

    public void Set(Exception ex)
    {
        _fields = ErrorMessages.FieldErrors(ex);
        Summary = ErrorMessages.CodeOf(ex) switch
        {
            "validation_failed" => "Please fix the highlighted fields.",
            "inactive_reference" or "invalid_transition" => ex.Message,
            _ => ErrorMessages.For(ex),
        };
    }

    public void Clear()
    {
        _fields = new Dictionary<string, string[]>();
        Summary = null;
    }

    /// <summary>Removes the message of one field once the user edits it.</summary>
    public void Clear(string field)
    {
        if (!_fields.ContainsKey(field)) return;
        _fields = _fields.Where(kv => !string.Equals(kv.Key, field, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }
}
