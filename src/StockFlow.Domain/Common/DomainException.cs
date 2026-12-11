namespace StockFlow.Domain.Common;

/// <summary>Raised when a business rule is violated (e.g. insufficient stock, invalid status transition).</summary>
public class DomainException(string message) : Exception(message);
