using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Numbering;

/// <summary>
/// Allocates document numbers PREFIX-YYYY-NNNNN (BR-GEN-02). Year = business-time-zone year. The sequence row is
/// incremented atomically (MERGE ... WITH (HOLDLOCK) ... OUTPUT); call it inside the transaction that saves the
/// document so the number and the document commit together (a rollback leaves a gap, which is allowed).
/// </summary>
public interface IDocumentNumberService
{
    Task<string> NextAsync(DocumentType type, CancellationToken cancellationToken = default);
}

public sealed class DocumentNumberService(IStockFlowDbContext db, IBusinessClock clock, ICurrentUser user) : IDocumentNumberService
{
    public async Task<string> NextAsync(DocumentType type, CancellationToken cancellationToken = default)
    {
        var year = (short)clock.Today.Year;
        var code = type.ToString();
        var now = clock.UtcNow;
        var userId = user.UserIdOrSystem();

        var numbers = await db.Database.SqlQuery<int>($"""
            MERGE [setup].[DocumentSequence] WITH (HOLDLOCK) AS t
            USING (SELECT CAST({code} AS char(3)) AS DocumentType, CAST({year} AS smallint) AS [Year]) AS s
               ON t.[DocumentType] = s.[DocumentType] AND t.[Year] = s.[Year]
            WHEN MATCHED THEN
                UPDATE SET t.[NextNumber] = t.[NextNumber] + 1, t.[ModifiedAt] = {now}, t.[ModifiedBy] = {userId}
            WHEN NOT MATCHED THEN
                INSERT ([DocumentType], [Year], [NextNumber], [CreatedAt], [CreatedBy])
                VALUES (s.[DocumentType], s.[Year], 2, {now}, {userId})
            OUTPUT CASE WHEN $action = 'INSERT' THEN 1 ELSE deleted.[NextNumber] END AS [Value];
            """).ToListAsync(cancellationToken);

        return Format(type, year, numbers.Single());
    }

    public static string Format(DocumentType type, int year, int number) => $"{type}-{year:D4}-{number:D5}";
}
