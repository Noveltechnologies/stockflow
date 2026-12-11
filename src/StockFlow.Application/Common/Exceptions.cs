namespace StockFlow.Application.Common;

/// <summary>Requested resource does not exist. Maps to HTTP 404.</summary>
public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Input failed validation. Maps to HTTP 400 with per-field errors.</summary>
public sealed class ValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("One or more validation errors occurred.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;

    public ValidationException(string field, string error)
        : this(new Dictionary<string, string[]> { [field] = [error] }) { }
}

/// <summary>Request conflicts with current state (duplicate SKU, concurrent update, duplicate posting). Maps to HTTP 409.</summary>
public sealed class ConflictException(string message) : Exception(message);
