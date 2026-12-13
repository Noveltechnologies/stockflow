using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Web.Mocks.StockDocs;

/// <summary>
/// In-memory data for the stock adjustment and transfer mocks (UI-R1/UI-R6): products, balances per warehouse,
/// adjustments, transfers and idempotency replays. Singleton; every access goes through <see cref="Sync"/>.
/// Warehouse ids are resolved from the real Warehouses table by code (MAIN, NORTH, SOUTH) so scope checks and
/// WarehouseSelect agree with the signed-in user.
/// </summary>
public sealed class MockStockDocsStore
{
    private readonly IServiceScopeFactory _scopes;
    private IReadOnlyList<MockWarehouse>? _warehouses;
    private readonly Dictionary<string, MockReplay> _replays = new();

    public MockStockDocsStore(IServiceScopeFactory scopes)
    {
        _scopes = scopes;
        MockStockDocsSampleData.Fill(this);
    }

    /// <summary>Lock object: hold it for every read or change of the collections below.</summary>
    public object Sync { get; } = new();

    public List<MockProduct> Products { get; } = [];
    public Dictionary<(string Warehouse, int ProductId), MockBalance> Balances { get; } = new();
    public List<MockAdjustment> Adjustments { get; } = [];
    public List<MockTransfer> Transfers { get; } = [];

    private int _nextLineId = 1;
    public int NextLineId() => _nextLineId++;

    public IReadOnlyList<MockWarehouse> Warehouses => _warehouses ??= LoadWarehouses();

    public MockWarehouse Warehouse(string code) => Warehouses.First(w => w.Code == code);

    public MockWarehouse? WarehouseById(int id) => Warehouses.FirstOrDefault(w => w.Id == id);

    public MockProduct? Product(int id) => Products.FirstOrDefault(p => p.Id == id);

    public MockBalance Balance(string warehouse, int productId)
    {
        if (!Balances.TryGetValue((warehouse, productId), out var b))
        {
            b = new MockBalance();
            Balances[(warehouse, productId)] = b;
        }
        return b;
    }

    public decimal OnHand(string warehouse, int productId) =>
        Balances.TryGetValue((warehouse, productId), out var b) ? b.OnHand : 0m;

    public decimal Available(string warehouse, int productId) =>
        Balances.TryGetValue((warehouse, productId), out var b) ? b.OnHand - b.Reserved : 0m;

    public string NextNumber(string prefix, IEnumerable<string> existing, int year)
    {
        var max = existing.Where(n => n.StartsWith($"{prefix}-{year}-", StringComparison.Ordinal))
            .Select(n => int.TryParse(n[^5..], out var i) ? i : 0).DefaultIfEmpty(0).Max();
        return $"{prefix}-{year}-{max + 1:00000}";
    }

    /// <summary>
    /// Idempotency (05-api): same key + same operation and body → the stored result; same key with anything
    /// different → 422 idempotency_mismatch. Call inside <see cref="Sync"/>.
    /// </summary>
    public bool TryReplay<T>(Guid key, string operation, string user, object body, out T? result) where T : class
    {
        result = null;
        if (!_replays.TryGetValue(key.ToString(), out var replay)) return false;
        if (replay.Operation != operation || replay.User != user || replay.Hash != Hash(body)) throw AppException.IdempotencyMismatch();
        result = (T)replay.Result;
        return true;
    }

    public void SaveReplay(Guid key, string operation, string user, object body, object result) =>
        _replays[key.ToString()] = new MockReplay(operation, user, Hash(body), result);

    private static string Hash(object body) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body))));

    private IReadOnlyList<MockWarehouse> LoadWarehouses()
    {
        var fallback = new List<MockWarehouse>
        {
            new(1, "MAIN", "Main Warehouse"), new(2, "NORTH", "North Depot"), new(3, "SOUTH", "South Depot"),
        };
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IStockFlowDbContext>();
            var rows = db.Warehouses.AsNoTracking().Where(w => w.Code == "MAIN" || w.Code == "NORTH" || w.Code == "SOUTH")
                .Select(w => new MockWarehouse(w.WarehouseId, w.Code, w.Name)).ToList();
            return rows.Count == 3 ? rows.OrderBy(w => w.Code == "MAIN" ? 0 : w.Code == "NORTH" ? 1 : 2).ToList() : fallback;
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private sealed record MockReplay(string Operation, string User, string Hash, object Result);
}

public sealed record MockWarehouse(int Id, string Code, string Name);

public sealed record MockUser(string Email, string Name);

public sealed class MockProduct
{
    public int Id { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "PCS";
    public bool AllowsDecimal { get; init; }
    /// <summary>Null until first received (no average cost yet).</summary>
    public decimal? AverageCost { get; set; }
}

public sealed class MockBalance
{
    public decimal OnHand { get; set; }
    public decimal Reserved { get; set; }
    public bool HasTransactions { get; set; }
}

public abstract class MockDocument
{
    public int Id { get; init; }
    public string Number { get; init; } = "";
    public long Version { get; private set; } = 1;
    public DateTime CreatedAt { get; init; }
    public MockUser CreatedBy { get; init; } = new("", "");
    public DateTime? SubmittedAt { get; set; }
    public MockUser? SubmittedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public MockUser? ApprovedBy { get; set; }
    public string? RejectedReason { get; set; }
    public MockUser? RejectedBy { get; set; }
    public DateTime? RejectedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public MockUser? CancelledBy { get; set; }
    public string? Notes { get; set; }

    public byte[] RowVersion
    {
        get
        {
            var bytes = BitConverter.GetBytes(Version);
            if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
            return bytes;
        }
    }

    public void Touch() => Version++;

    /// <summary>409 version_conflict when the caller's rowVersion is stale.</summary>
    public void EnsureVersion(byte[]? rowVersion)
    {
        if (rowVersion is null || !rowVersion.AsSpan().SequenceEqual(RowVersion)) throw AppException.VersionConflict();
    }
}

public sealed class MockAdjustment : MockDocument
{
    public string Warehouse { get; set; } = "";
    public AdjustmentReason Reason { get; set; }
    public AdjustmentStatus Status { get; set; } = AdjustmentStatus.Draft;
    public DateTime? PostedAt { get; set; }
    public DateTime? ReversedAt { get; set; }
    public MockUser? ReversedBy { get; set; }
    public string? ReverseReason { get; set; }
    public List<MockAdjustmentLine> Lines { get; set; } = [];
}

public sealed class MockAdjustmentLine
{
    public int Id { get; init; }
    public int ProductId { get; init; }
    public AdjustmentLineMode Mode { get; init; }
    public decimal? CountedQuantity { get; init; }
    public decimal? QuantityChange { get; init; }
    public decimal? OnHandAtSubmit { get; set; }
    public decimal? PostedQuantityChange { get; set; }
    public decimal? UnitCost { get; set; }
}

public sealed class MockTransfer : MockDocument
{
    public string Source { get; set; } = "";
    public string Destination { get; set; } = "";
    public TransferStatus Status { get; set; } = TransferStatus.Draft;
    public DateTime? DispatchedAt { get; set; }
    public MockUser? DispatchedBy { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public MockUser? ReceivedBy { get; set; }
    public DateTime? VarianceAcknowledgedAt { get; set; }
    public MockUser? VarianceAcknowledgedBy { get; set; }
    public string? CancelReason { get; set; }
    public List<MockTransferLine> Lines { get; set; } = [];
}

public sealed class MockTransferLine
{
    public int Id { get; init; }
    public int ProductId { get; init; }
    public decimal QuantityRequested { get; init; }
    public decimal QuantityDispatched { get; set; }
    public decimal QuantityReceived { get; set; }
    public decimal? UnitCost { get; set; }
    public string? VarianceReason { get; set; }
}
