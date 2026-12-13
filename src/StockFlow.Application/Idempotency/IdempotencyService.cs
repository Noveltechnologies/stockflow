using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Domain.Setup;

namespace StockFlow.Application.Idempotency;

/// <summary>A stored response for an Idempotency-Key.</summary>
public sealed record IdempotentResponse(int StatusCode, string ResponseBody)
{
    public T? Deserialize<T>() => JsonSerializer.Deserialize<T>(ResponseBody, IdempotencyService.Json);
}

/// <summary>
/// Idempotency-Key handling (BR-INV-03, 05-api.md). Typical use inside the posting transaction:
/// <code>
/// var hash = IdempotencyService.ComputeHash(request);
/// if (await idempotency.TryGetAsync(key, "goods-receipts/post", hash, ct) is { } stored) return stored.Deserialize&lt;Result&gt;()!;
/// ... do the work ...
/// idempotency.Save(key, "goods-receipts/post", hash, 200, result);   // added to the same transaction
/// await db.SaveChangesAsync(ct);
/// </code>
/// Same key + same user + same endpoint + same hash → the stored response. Anything else with the same key → 422 idempotency_mismatch.
/// </summary>
public interface IIdempotencyService
{
    Task<IdempotentResponse?> TryGetAsync(Guid key, string endpoint, string requestHash, CancellationToken cancellationToken = default);

    /// <summary>Adds the record to the DbContext (no SaveChanges) so it commits with the work.</summary>
    void Save(Guid key, string endpoint, string requestHash, int statusCode, object response);

    /// <summary>Deletes records older than 7 days. Returns the number removed.</summary>
    Task<int> PurgeExpiredAsync(CancellationToken cancellationToken = default);
}

public sealed class IdempotencyService(IStockFlowDbContext db, ICurrentUser user, IBusinessClock clock) : IIdempotencyService
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IdempotentResponse?> TryGetAsync(Guid key, string endpoint, string requestHash, CancellationToken cancellationToken = default)
    {
        var record = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(r => r.IdempotencyKey == key, cancellationToken);
        if (record is null) return null;
        if (record.CreatedAt < clock.UtcNow - IdempotencyRecord.RetentionPeriod) return null;
        if (record.UserId != user.UserIdOrSystem() || record.Endpoint != endpoint || record.RequestHash != requestHash)
            throw AppException.IdempotencyMismatch();
        return new IdempotentResponse(record.StatusCode, record.ResponseBody);
    }

    public void Save(Guid key, string endpoint, string requestHash, int statusCode, object response)
    {
        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            IdempotencyKey = key,
            UserId = user.UserIdOrSystem(),
            Endpoint = endpoint.Length <= 200 ? endpoint : endpoint[..200],
            RequestHash = requestHash,
            StatusCode = (short)statusCode,
            ResponseBody = response as string ?? JsonSerializer.Serialize(response, Json),
            CreatedAt = clock.UtcNow,
        });
    }

    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = clock.UtcNow - IdempotencyRecord.RetentionPeriod;
        return await db.IdempotencyRecords.Where(r => r.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>SHA-256 of the UTF-8 body as 64 lower-case hex characters.</summary>
    public static string ComputeHash(string body) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body ?? "")));

    /// <summary>SHA-256 of the request serialized as camelCase JSON.</summary>
    public static string ComputeHash<T>(T request) => ComputeHash(JsonSerializer.Serialize(request, Json));
}
