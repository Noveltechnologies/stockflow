using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Idempotency;
using StockFlow.Domain.Common;

namespace StockFlow.Application.Inventory.Posting;

/// <summary>
/// <see cref="IPostingUnitOfWork"/>: transaction + Idempotency-Key + deadlock retry around a document action
/// (posting algorithm steps 1 and 9, "retried up to three times with the same idempotency key before returning 503").
/// Retries come from the DbContext's SQL Server execution strategy (EnableRetryOnFailure(3): deadlocks 1205 and
/// timeouts), which re-runs the whole work delegate in a fresh transaction.
/// </summary>
public sealed class PostingUnitOfWorkService(
    IStockFlowDbContext db,
    IIdempotencyService idempotency,
    ILogger<PostingUnitOfWorkService> logger) : IPostingUnitOfWork
{
    public async Task<T> RunAsync<T>(Guid idempotencyKey, string endpoint, string requestHash, Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (idempotencyKey == Guid.Empty) throw AppException.Validation("Idempotency-Key", "An Idempotency-Key header (UUID) is required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);

        if (db.Database.CurrentTransaction is not null)
            return await RunOnceAsync(idempotencyKey, endpoint, requestHash, work, cancellationToken); // nested: the outer unit of work owns retries

        try
        {
            return await db.ExecuteInTransactionAsync(ct => RunOnceAsync(idempotencyKey, endpoint, requestHash, work, ct), cancellationToken);
        }
        catch (Exception ex) when (IsConcurrentDuplicate(ex))
        {
            // Another request with the same key committed first (double click, client retry): replay its response.
            db.ChangeTracker.Clear();
            if (await idempotency.TryGetAsync(idempotencyKey, endpoint, requestHash, cancellationToken) is { } stored)
                return stored.Deserialize<T>()!;
            throw;
        }
        catch (Exception ex) when (ex is RetryLimitExceededException || SqlErrors.IsDeadlockOrTimeout(ex))
        {
            logger.LogWarning(ex, "Stock action {Endpoint} gave up after retries (key {Key})", endpoint, idempotencyKey);
            throw AppException.Unavailable();
        }
    }

    private async Task<T> RunOnceAsync<T>(Guid key, string endpoint, string hash, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (await idempotency.TryGetAsync(key, endpoint, hash, ct) is { } stored)
            return stored.Deserialize<T>()!;
        var result = await work(ct);
        idempotency.Save(key, endpoint, hash, 200, result!);
        await db.SaveChangesAsync(ct);
        return result;
    }

    private static bool IsConcurrentDuplicate(Exception ex) =>
        ex is DomainException { Code: ErrorCodes.AlreadyPosted } || SqlErrors.IsUniqueViolation(ex);
}
