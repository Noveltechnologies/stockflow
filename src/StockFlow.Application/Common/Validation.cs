using StockFlow.Domain.Common;

namespace StockFlow.Application.Common;

/// <summary>
/// Collects field errors and throws one validation_failed <see cref="AppException"/> (400). Field names are
/// camelCase paths matching the request DTO, e.g. "name" or "lines[2].quantity".
/// </summary>
public sealed class ValidationBuilder
{
    private readonly List<FieldError> _errors = [];

    public bool HasErrors => _errors.Count > 0;

    public ValidationBuilder Add(string field, string detail)
    {
        _errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, detail));
        return this;
    }

    public ValidationBuilder When(bool condition, string field, string detail) => condition ? Add(field, detail) : this;

    public ValidationBuilder Required(string? value, string field, string label, int? maxLength = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return Add(field, $"{label} is required.");
        if (maxLength is { } max && value.Trim().Length > max) return Add(field, $"{label} can be at most {max} characters.");
        return this;
    }

    public ValidationBuilder MaxLength(string? value, string field, string label, int maxLength) =>
        When(value is not null && value.Trim().Length > maxLength, field, $"{label} can be at most {maxLength} characters.");

    /// <summary>Quantity rule (BR-GEN-07): &gt; 0, at most 4 decimals, whole number when the unit disallows decimals.</summary>
    public ValidationBuilder Quantity(decimal value, string field, bool allowsDecimal = true, bool allowZero = false)
    {
        if (value < 0 || (!allowZero && value == 0)) return Add(field, allowZero ? "Quantity can't be negative." : "Quantity must be greater than 0.");
        if (decimal.Round(value, 4) != value) return Add(field, "Quantity can have at most 4 decimals.");
        if (!allowsDecimal && decimal.Truncate(value) != value) return Add(field, "This unit accepts whole numbers only.");
        return this;
    }

    public ValidationBuilder Percent(decimal value, string field, string label) =>
        When(value is < 0 or > 100, field, $"{label} must be between 0 and 100.");

    public ValidationBuilder Price(decimal value, string field, string label = "Price")
    {
        if (value < 0) return Add(field, $"{label} can't be negative.");
        return When(decimal.Round(value, 4) != value, field, $"{label} can have at most 4 decimals.");
    }

    public void ThrowIfAny()
    {
        if (HasErrors) throw AppException.Validation(_errors.ToList());
    }
}
