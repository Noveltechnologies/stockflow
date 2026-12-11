namespace StockFlow.Application.Common;

/// <summary>Current user identity, resolved by the API layer. Null user name means system/anonymous.</summary>
public interface ICurrentUser
{
    string? UserName { get; }
}
