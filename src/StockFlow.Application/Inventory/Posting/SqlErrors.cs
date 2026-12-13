using System.Data.Common;

namespace StockFlow.Application.Inventory.Posting;

/// <summary>
/// Classifies SQL Server errors without referencing the SQL Server provider (Application references EF Relational
/// only): reads SqlException.Number by reflection along the inner-exception chain.
/// </summary>
internal static class SqlErrors
{
    public static bool IsUniqueViolation(Exception exception) => Numbers(exception).Any(n => n is 2601 or 2627);

    /// <summary>Deadlock victim (1205), lock request timeout (1222) or command timeout (-2).</summary>
    public static bool IsDeadlockOrTimeout(Exception exception) =>
        exception is TimeoutException || Numbers(exception).Any(n => n is 1205 or 1222 or -2);

    public static IEnumerable<int> Numbers(Exception? exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is DbException && ex.GetType().GetProperty("Number")?.GetValue(ex) is int number)
                yield return number;
        }
    }
}
