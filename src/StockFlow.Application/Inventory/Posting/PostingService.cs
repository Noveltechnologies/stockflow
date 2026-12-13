using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Calculations;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;

namespace StockFlow.Application.Inventory.Posting;

/// <summary>
/// Implements the posting algorithm of 03-data-model.md ("Posting algorithm", steps 1–9) in the caller's transaction.
/// Balance changes are single conditional set-based statements (no read-modify-write), taken in
/// (ProductId, WarehouseId) order — product row before its balances — so concurrent postings cannot deadlock or
/// drive stock negative (BR-INV-04, AT-04). The database check constraints are the backstop.
/// </summary>
public sealed class PostingService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuditWriter audit,
    IBusinessClock clock,
    IEnumerable<IPostingFaultInjector> faultInjectors,
    ILogger<PostingService> logger) : IPostingService
{
    private DbProviderFactory? _factory;

    // ------------------------------------------------------------------ post / reverse

    public Task<PostingResult> PostAsync(PostingRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PostingValidation.ValidatePost(request);
        return InTransaction(ct => PostCoreAsync(request, ct), cancellationToken);
    }

    public Task<PostingResult> ReverseAsync(ReversalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PostingValidation.ValidateReversal(request);
        return InTransaction(ct => ReverseCoreAsync(request, ct), cancellationToken);
    }

    private async Task<PostingResult> PostCoreAsync(PostingRequest request, CancellationToken ct)
    {
        // 1. Idempotency: same key for the same document → the stored result.
        if (await ReplayAsync(request.IdempotencyKey, request.SourceType, request.SourceId, false, ct) is { } replay)
            return replay;

        // BR-INV-05: product and warehouse active when the posting runs (AT-09).
        var refs = await LoadReferencesAsync(request.Lines.Select(l => new StockKey(l.ProductId, l.WarehouseId)), ct);

        // 3. One StockPosting per document (unique SourceType, SourceId, IsReversal → 409 already_posted, AT-06).
        var now = clock.UtcNow;
        var posting = new StockPosting
        {
            SourceType = request.SourceType,
            SourceId = request.SourceId,
            IsReversal = false,
            IdempotencyKey = request.IdempotencyKey,
            PostedAt = now,
            PostedBy = user.UserIdOrSystem(),
        };
        await InsertPostingAsync(posting, request.DocumentNumber, false, ct);

        var lines = request.Lines.Select((l, i) => new WorkLine(i, l.SourceLineId, l.ProductId, l.WarehouseId, l.TransactionType,
            l.Quantity, l.UnitCost is { } c ? AverageCostCalculator.Round(c) : null, l.UpdatesAverageCost, false, l.ConsumesReservation, null)).ToList();

        var summary = $"{Describe(request.SourceType, request.SourceId, request.DocumentNumber)} posted: {lines.Count} line(s)";
        return await ApplyAsync(posting, lines, refs, now, AuditActions.Post, summary, ct);
    }

    private async Task<PostingResult> ReverseCoreAsync(ReversalRequest request, CancellationToken ct)
    {
        if (await ReplayAsync(request.IdempotencyKey, request.SourceType, request.SourceId, true, ct) is { } replay)
            return replay;

        var original = await db.StockPostings.AsNoTracking()
            .Where(p => p.SourceType == request.SourceType && p.SourceId == request.SourceId && !p.IsReversal)
            .Select(p => new { p.StockPostingId })
            .FirstOrDefaultAsync(ct)
            ?? throw new AppException(ErrorCodes.InvalidTransition, "This document has not been posted, so it can't be reversed.",
                [new FieldError(ErrorCodes.InvalidTransition, "status", "Not posted")]);

        if (await db.StockPostings.AnyAsync(p => p.ReversesPostingId == original.StockPostingId, ct))
            throw ReversedAlready(request.DocumentNumber);

        var originalRows = await db.StockTransactions.AsNoTracking()
            .Where(t => t.StockPostingId == original.StockPostingId)
            .OrderBy(t => t.StockTransactionId)
            .ToListAsync(ct);

        var refs = await LoadReferencesAsync(originalRows.Select(t => new StockKey(t.ProductId, t.WarehouseId)), ct);

        var now = clock.UtcNow;
        var posting = new StockPosting
        {
            SourceType = request.SourceType,
            SourceId = request.SourceId,
            IsReversal = true,
            ReversesPostingId = original.StockPostingId,
            IdempotencyKey = request.IdempotencyKey,
            PostedAt = now,
            PostedBy = user.UserIdOrSystem(),
        };
        await InsertPostingAsync(posting, request.DocumentNumber, true, ct);

        // Exact offsets: same type, negated quantity, original unit cost, reference to the original row (BR-INV-06).
        var lines = originalRows.Select((t, i) => new WorkLine(i, t.SourceLineId, t.ProductId, t.WarehouseId, t.TransactionType,
            -t.Quantity, t.UnitCost,
            UpdatesAverageCost: false,
            RevertsAverageCost: t.Quantity > 0 && t.TransactionType is TransactionType.PurchaseReceipt or TransactionType.OpeningStock, // BR-COST-05
            AdjustsReservation: request.RestoreReservations && t.Quantity < 0, // BR-SAL-09
            ReversesTransactionId: t.StockTransactionId)).ToList();

        var summary = $"{Describe(request.SourceType, request.SourceId, request.DocumentNumber)} reversed: {lines.Count} line(s)";
        return await ApplyAsync(posting, lines, refs, now, AuditActions.Reverse, summary, ct);
    }

    /// <summary>Steps 4–9: ordered conditional balance updates, average cost, ledger rows, audit.</summary>
    private async Task<PostingResult> ApplyAsync(StockPosting posting, List<WorkLine> lines, References refs, DateTime now,
        string auditAction, string auditSummary, CancellationToken ct)
    {
        var userId = user.UserIdOrSystem();
        // 4. Lock order: (ProductId, WarehouseId); within a product the product row first, then its balances.
        var ordered = lines.OrderBy(l => l.ProductId).ThenBy(l => l.WarehouseId).ThenBy(l => l.Index).ToList();
        var shorts = new List<InsufficientStockLine>();
        var applied = new List<(WorkLine Line, decimal UnitCost, decimal BalanceAfter)>();

        foreach (var group in ordered.GroupBy(l => l.ProductId))
        {
            var product = refs.Products[group.Key];
            var changesCost = group.Any(l => l.UpdatesAverageCost || l.RevertsAverageCost);
            decimal average;
            if (changesCost)
            {
                // 6. Inbound cost postings lock the product row (UPDLOCK) for the average-cost update (BR-COST-01).
                average = await LockProductAverageAsync(product.ProductId, ct);
            }
            else
            {
                average = product.AverageCost;
                if (!product.HasTransactions) await MarkHasTransactionsAsync(product.ProductId, ct);
            }

            foreach (var line in group)
            {
                var unitCost = line.UnitCost ?? average; // BR-COST-02: outbound and at-average lines record the current average
                if (line.UpdatesAverageCost || line.RevertsAverageCost)
                {
                    var totalOnHand = await TotalOnHandAsync(line.ProductId, ct); // Q across ALL warehouses, before this line
                    average = line.UpdatesAverageCost
                        ? AverageCostCalculator.AfterInbound(totalOnHand, average, line.Quantity, unitCost)            // BR-COST-01/04
                        : AverageCostCalculator.AfterInboundReversal(totalOnHand, average, -line.Quantity, unitCost); // BR-COST-05
                }

                // 5. One conditional statement per line; zero rows = insufficient stock.
                var balance = await ApplyBalanceAsync(line, now, userId, ct);
                if (balance is null)
                {
                    shorts.Add(await ShortLineAsync(line, refs, ct));
                    continue;
                }
                applied.Add((line, unitCost, balance.QuantityOnHand));
            }

            if (changesCost) await UpdateProductCostAsync(product.ProductId, average, ct);
        }

        if (shorts.Count > 0)
        {
            logger.LogInformation("Posting {SourceType} {SourceId} rejected: {Count} short line(s)", posting.SourceType, posting.SourceId, shorts.Count);
            throw AppException.InsufficientStock(shorts);
        }

        // 7. Ledger rows with unit cost and balance after.
        var rows = applied.Select(a => new StockTransaction
        {
            StockPostingId = posting.StockPostingId,
            ProductId = a.Line.ProductId,
            WarehouseId = a.Line.WarehouseId,
            TransactionType = a.Line.Type,
            Quantity = a.Line.Quantity,
            UnitCost = a.UnitCost,
            BalanceAfter = a.BalanceAfter,
            SourceType = posting.SourceType,
            SourceId = posting.SourceId,
            SourceLineId = a.Line.SourceLineId,
            ReversesTransactionId = a.Line.ReversesTransactionId,
            TransactionDate = now,
        }).ToList();
        db.StockTransactions.AddRange(rows);

        // 9. Audit entry (same transaction); the caller's unit of work stores the idempotent response.
        audit.Write(auditAction, nameof(StockPosting), posting.StockPostingId.ToString(), auditSummary,
            new { posting.SourceType, posting.SourceId, posting.IsReversal, posting.ReversesPostingId, Lines = rows.Count });
        await db.SaveChangesAsync(ct);

        foreach (var injector in faultInjectors)
            await injector.AfterLedgerInsertAsync(posting.StockPostingId, ct);

        // Balance → last ledger row applied.
        foreach (var last in rows.GroupBy(r => new StockKey(r.ProductId, r.WarehouseId)).Select(g => g.Last()))
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE [inventory].[InventoryBalance] SET [LastTransactionId] = {last.StockTransactionId}
                WHERE [ProductId] = {last.ProductId} AND [WarehouseId] = {last.WarehouseId}
                """, ct);
        }

        return ToResult(posting, rows);
    }

    // ------------------------------------------------------------------ reservations

    public Task ReserveAsync(IReadOnlyList<ReservationLine> lines, CancellationToken cancellationToken = default)
    {
        PostingValidation.ValidateReservations(lines);
        return InTransaction(async ct =>
        {
            var refs = await LoadReferencesAsync(lines.Select(l => new StockKey(l.ProductId, l.WarehouseId)), ct);
            var now = clock.UtcNow;
            var userId = user.UserIdOrSystem();
            var totals = Aggregate(lines);
            var applied = new List<(StockKey Key, decimal Quantity)>();
            var shortKeys = new HashSet<StockKey>();

            foreach (var (key, quantity) in totals)
            {
                var row = await FirstOrNullAsync(db.Database.SqlQuery<BalanceRow>($"""
                    UPDATE [inventory].[InventoryBalance]
                    SET [QuantityReserved] = [QuantityReserved] + {Dec("q", quantity)},
                        [LastUpdatedAt] = {now}, [ModifiedAt] = {now}, [ModifiedBy] = {userId}
                    OUTPUT inserted.[QuantityOnHand] AS [QuantityOnHand], inserted.[QuantityReserved] AS [QuantityReserved]
                    WHERE [ProductId] = {key.ProductId} AND [WarehouseId] = {key.WarehouseId}
                      AND [QuantityOnHand] - [QuantityReserved] - {Dec("q2", quantity)} >= 0
                    """), ct);
                if (row is null) shortKeys.Add(key);
                else applied.Add((key, quantity));
            }

            if (shortKeys.Count == 0) return true;

            // All or nothing (BR-SAL-03): undo what was reserved even if the caller swallows the exception.
            foreach (var (key, quantity) in applied)
                await ChangeReservedUncheckedAsync(key, -quantity, now, userId, ct);

            var shortLines = new List<InsufficientStockLine>();
            foreach (var line in lines.Where(l => shortKeys.Contains(new StockKey(l.ProductId, l.WarehouseId))))
            {
                var snapshot = await ReadBalanceAsync(new StockKey(line.ProductId, line.WarehouseId), ct);
                shortLines.Add(new InsufficientStockLine(line.ProductId, refs.Products[line.ProductId].Sku, line.WarehouseId,
                    refs.Warehouses[line.WarehouseId].Name, Math.Max(0, snapshot.Available), line.Quantity, line.SourceLineId));
            }
            throw AppException.InsufficientStock(shortLines);
        }, cancellationToken);
    }

    public Task ReleaseAsync(IReadOnlyList<ReservationLine> lines, CancellationToken cancellationToken = default)
    {
        PostingValidation.ValidateReservations(lines);
        return InTransaction(async ct =>
        {
            var now = clock.UtcNow;
            var userId = user.UserIdOrSystem();
            foreach (var (key, quantity) in Aggregate(lines))
            {
                var affected = await db.Database.ExecuteSqlAsync($"""
                    UPDATE [inventory].[InventoryBalance]
                    SET [QuantityReserved] = [QuantityReserved] - {Dec("q", quantity)},
                        [LastUpdatedAt] = {now}, [ModifiedAt] = {now}, [ModifiedBy] = {userId}
                    WHERE [ProductId] = {key.ProductId} AND [WarehouseId] = {key.WarehouseId}
                      AND [QuantityReserved] - {Dec("q2", quantity)} >= 0
                    """, ct);
                if (affected == 0)
                    throw new InvalidOperationException(
                        $"Cannot release {quantity} of product {key.ProductId} at warehouse {key.WarehouseId}: less than that is reserved.");
            }
            return true;
        }, cancellationToken);
    }

    // ------------------------------------------------------------------ reads for document services

    public async Task<IReadOnlyDictionary<StockKey, BalanceSnapshot>> LockBalancesAsync(IEnumerable<StockKey> keys, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("LockBalancesAsync needs an open transaction (call it inside IPostingUnitOfWork.RunAsync).");
        var result = new Dictionary<StockKey, BalanceSnapshot>();
        foreach (var key in keys.Distinct().OrderBy(k => k.ProductId).ThenBy(k => k.WarehouseId))
        {
            var row = await FirstOrNullAsync(db.Database.SqlQuery<BalanceRow>($"""
                SELECT [QuantityOnHand], [QuantityReserved] FROM [inventory].[InventoryBalance] WITH (UPDLOCK, ROWLOCK)
                WHERE [ProductId] = {key.ProductId} AND [WarehouseId] = {key.WarehouseId}
                """), cancellationToken);
            result[key] = new BalanceSnapshot(key.ProductId, key.WarehouseId, row?.QuantityOnHand ?? 0, row?.QuantityReserved ?? 0);
        }
        return result;
    }

    public async Task<PostingResult?> FindPostingAsync(PostingSourceType sourceType, int sourceId, bool isReversal = false, CancellationToken cancellationToken = default)
    {
        var posting = await db.StockPostings.AsNoTracking()
            .FirstOrDefaultAsync(p => p.SourceType == sourceType && p.SourceId == sourceId && p.IsReversal == isReversal, cancellationToken);
        return posting is null ? null : await LoadResultAsync(posting, cancellationToken);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<T> InTransaction<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var outermost = db.Database.CurrentTransaction is null;
        try
        {
            return await db.ExecuteInTransactionAsync(work, cancellationToken);
        }
        catch (RetryLimitExceededException ex) when (outermost)
        {
            logger.LogWarning(ex, "Posting retries exhausted");
            throw AppException.Unavailable();
        }
    }

    private async Task<PostingResult?> ReplayAsync(Guid key, PostingSourceType sourceType, int sourceId, bool isReversal, CancellationToken ct)
    {
        var existing = await db.StockPostings.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == key, ct);
        if (existing is null) return null;
        if (existing.SourceType != sourceType || existing.SourceId != sourceId || existing.IsReversal != isReversal)
            throw AppException.IdempotencyMismatch();
        return await LoadResultAsync(existing, ct);
    }

    private async Task<PostingResult> LoadResultAsync(StockPosting posting, CancellationToken ct)
    {
        var rows = await db.StockTransactions.AsNoTracking()
            .Where(t => t.StockPostingId == posting.StockPostingId)
            .OrderBy(t => t.StockTransactionId)
            .ToListAsync(ct);
        return ToResult(posting, rows);
    }

    private static PostingResult ToResult(StockPosting posting, IEnumerable<StockTransaction> rows) => new()
    {
        StockPostingId = posting.StockPostingId,
        SourceType = posting.SourceType,
        SourceId = posting.SourceId,
        IsReversal = posting.IsReversal,
        ReversesPostingId = posting.ReversesPostingId,
        PostedAt = posting.PostedAt,
        Lines = rows.Select(t => new PostingLineResult(t.StockTransactionId, t.SourceLineId, t.ProductId, t.WarehouseId,
            t.TransactionType, t.Quantity, t.UnitCost, t.BalanceAfter, t.ReversesTransactionId)).ToList(),
    };

    private async Task InsertPostingAsync(StockPosting posting, string? documentNumber, bool isReversal, CancellationToken ct)
    {
        db.StockPostings.Add(posting);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SqlErrors.IsUniqueViolation(ex) && (ex.InnerException?.Message.Contains("StockPosting", StringComparison.Ordinal) ?? false))
        {
            db.Entry(posting).State = EntityState.Detached;
            throw isReversal ? ReversedAlready(documentNumber) : AppException.AlreadyPosted(documentNumber);
        }
    }

    private static AppException ReversedAlready(string? documentNumber) =>
        new(ErrorCodes.AlreadyPosted, documentNumber is null ? "This document has already been reversed." : $"{documentNumber} has already been reversed.");

    private async Task<References> LoadReferencesAsync(IEnumerable<StockKey> keys, CancellationToken ct)
    {
        var keyList = keys.ToList();
        var productIds = keyList.Select(k => k.ProductId).Distinct().ToList();
        var warehouseIds = keyList.Select(k => k.WarehouseId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.ProductId))
            .Select(p => new ProductRef(p.ProductId, p.Sku, p.Name, p.IsActive, p.AverageCost, p.HasTransactions))
            .ToDictionaryAsync(p => p.ProductId, ct);
        var warehouses = await db.Warehouses.AsNoTracking().Where(w => warehouseIds.Contains(w.WarehouseId))
            .Select(w => new WarehouseRef(w.WarehouseId, w.Code, w.Name, w.IsActive))
            .ToDictionaryAsync(w => w.WarehouseId, ct);

        for (var i = 0; i < keyList.Count; i++)
        {
            var key = keyList[i];
            if (!products.TryGetValue(key.ProductId, out var product))
                throw AppException.Validation($"lines[{i}].productId", $"Product {key.ProductId} does not exist.");
            if (!warehouses.TryGetValue(key.WarehouseId, out var warehouse))
                throw AppException.Validation($"lines[{i}].warehouseId", $"Warehouse {key.WarehouseId} does not exist.");
            if (!product.IsActive) throw AppException.InactiveReference($"{product.Sku} {product.Name}", $"lines[{i}].productId");
            if (!warehouse.IsActive) throw AppException.InactiveReference(warehouse.Name, $"lines[{i}].warehouseId");
        }
        return new References(products, warehouses);
    }

    /// <summary>Conditional balance update; creates the balance row on the first posting (BR-INV-07). Null = insufficient stock.</summary>
    private async Task<BalanceRow?> ApplyBalanceAsync(WorkLine line, DateTime now, Guid userId, CancellationToken ct)
    {
        var reserved = line.AdjustsReservation ? line.Quantity : 0m;
        var row = await UpdateBalanceAsync(line, reserved, now, userId, ct);
        if (row is not null || line.Quantity < 0) return row;

        // Inbound to a product+warehouse without a balance row yet: create it (race-safe), then apply.
        await EnsureBalanceRowAsync(new StockKey(line.ProductId, line.WarehouseId), now, userId, ct);
        return await UpdateBalanceAsync(line, reserved, now, userId, ct);
    }

    private Task<BalanceRow?> UpdateBalanceAsync(WorkLine line, decimal reserved, DateTime now, Guid userId, CancellationToken ct) =>
        // BR-INV-04 in one statement. Ordinary line (reserved change 0): on hand − reserved + q ≥ 0.
        // Consuming a reservation (reserved change = q < 0): on hand + q ≥ 0 and reserved + q ≥ 0.
        FirstOrNullAsync(db.Database.SqlQuery<BalanceRow>($"""
            UPDATE [inventory].[InventoryBalance]
            SET [QuantityOnHand] = [QuantityOnHand] + {Dec("q", line.Quantity)},
                [QuantityReserved] = [QuantityReserved] + {Dec("r", reserved)},
                [LastUpdatedAt] = {now}, [ModifiedAt] = {now}, [ModifiedBy] = {userId}
            OUTPUT inserted.[QuantityOnHand] AS [QuantityOnHand], inserted.[QuantityReserved] AS [QuantityReserved]
            WHERE [ProductId] = {line.ProductId} AND [WarehouseId] = {line.WarehouseId}
              AND [QuantityOnHand] + {Dec("q2", line.Quantity)} >= 0
              AND [QuantityReserved] + {Dec("r2", reserved)} >= 0
              AND ([QuantityOnHand] + {Dec("q3", line.Quantity)}) - ([QuantityReserved] + {Dec("r3", reserved)}) >= 0
            """), ct);

    private async Task EnsureBalanceRowAsync(StockKey key, DateTime now, Guid userId, CancellationToken ct)
    {
        try
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO [inventory].[InventoryBalance]
                    ([ProductId], [WarehouseId], [QuantityOnHand], [QuantityReserved], [LastUpdatedAt], [CreatedAt], [CreatedBy])
                SELECT {key.ProductId}, {key.WarehouseId}, 0, 0, {now}, {now}, {userId}
                WHERE NOT EXISTS (SELECT 1 FROM [inventory].[InventoryBalance] WHERE [ProductId] = {key.ProductId} AND [WarehouseId] = {key.WarehouseId})
                """, ct);
        }
        catch (DbException ex) when (SqlErrors.IsUniqueViolation(ex))
        {
            // A concurrent first posting created the row and committed first: use it.
        }
    }

    private async Task ChangeReservedUncheckedAsync(StockKey key, decimal delta, DateTime now, Guid userId, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            UPDATE [inventory].[InventoryBalance]
            SET [QuantityReserved] = [QuantityReserved] + {Dec("d", delta)}, [LastUpdatedAt] = {now}, [ModifiedAt] = {now}, [ModifiedBy] = {userId}
            WHERE [ProductId] = {key.ProductId} AND [WarehouseId] = {key.WarehouseId}
            """, ct);

    private async Task<decimal> LockProductAverageAsync(int productId, CancellationToken ct) =>
        (await db.Database.SqlQuery<decimal>($"""
            SELECT [AverageCost] AS [Value] FROM [catalog].[Product] WITH (UPDLOCK, ROWLOCK) WHERE [ProductId] = {productId}
            """).ToListAsync(ct)).Single();

    /// <summary>Total on hand across all warehouses; waits for uncommitted writers (sees this transaction's own changes).</summary>
    private async Task<decimal> TotalOnHandAsync(int productId, CancellationToken ct) =>
        (await db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM([QuantityOnHand]), 0) AS [Value] FROM [inventory].[InventoryBalance] WITH (READCOMMITTEDLOCK)
            WHERE [ProductId] = {productId}
            """).ToListAsync(ct)).Single();

    private async Task UpdateProductCostAsync(int productId, decimal average, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            UPDATE [catalog].[Product] SET [AverageCost] = {Dec("a", average)}, [HasTransactions] = 1 WHERE [ProductId] = {productId}
            """, ct);

    private async Task MarkHasTransactionsAsync(int productId, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            UPDATE [catalog].[Product] SET [HasTransactions] = 1 WHERE [ProductId] = {productId} AND [HasTransactions] = 0
            """, ct);

    private async Task<BalanceSnapshot> ReadBalanceAsync(StockKey key, CancellationToken ct)
    {
        var row = await FirstOrNullAsync(db.Database.SqlQuery<BalanceRow>($"""
            SELECT [QuantityOnHand], [QuantityReserved] FROM [inventory].[InventoryBalance]
            WHERE [ProductId] = {key.ProductId} AND [WarehouseId] = {key.WarehouseId}
            """), ct);
        return new BalanceSnapshot(key.ProductId, key.WarehouseId, row?.QuantityOnHand ?? 0, row?.QuantityReserved ?? 0);
    }

    private async Task<InsufficientStockLine> ShortLineAsync(WorkLine line, References refs, CancellationToken ct)
    {
        var balance = await ReadBalanceAsync(new StockKey(line.ProductId, line.WarehouseId), ct);
        var available = line.AdjustsReservation && line.Quantity < 0
            ? Math.Min(balance.OnHand, balance.Reserved)   // dispatch: limited by on hand and by the reservation it consumes
            : balance.Available;
        return new InsufficientStockLine(line.ProductId, refs.Products[line.ProductId].Sku, line.WarehouseId,
            refs.Warehouses[line.WarehouseId].Name, Math.Max(0, available), Math.Abs(line.Quantity), line.SourceLineId);
    }

    private static async Task<T?> FirstOrNullAsync<T>(IQueryable<T> query, CancellationToken ct) where T : class =>
        (await query.ToListAsync(ct)).FirstOrDefault();

    private static List<(StockKey Key, decimal Quantity)> Aggregate(IEnumerable<ReservationLine> lines) =>
        lines.GroupBy(l => new StockKey(l.ProductId, l.WarehouseId))
            .OrderBy(g => g.Key.ProductId).ThenBy(g => g.Key.WarehouseId)
            .Select(g => (g.Key, g.Sum(l => l.Quantity)))
            .ToList();

    /// <summary>decimal(18,4) parameter (EF's default mapping for raw-SQL decimals is (18,2), which would round quantities).</summary>
    private DbParameter Dec(string name, decimal value)
    {
        _factory ??= DbProviderFactories.GetFactory(db.Database.GetDbConnection())
                     ?? throw new InvalidOperationException("No ADO.NET provider factory for the StockFlow connection.");
        var parameter = _factory.CreateParameter() ?? throw new InvalidOperationException("Provider cannot create parameters.");
        parameter.ParameterName = "@" + name;
        parameter.DbType = DbType.Decimal;
        parameter.Precision = 18;
        parameter.Scale = 4;
        parameter.Value = value;
        return parameter;
    }

    private static string Describe(PostingSourceType type, int id, string? number) =>
        number ?? $"{EnumDisplay.Label(type)} {id}";

    private sealed record WorkLine(int Index, int SourceLineId, int ProductId, int WarehouseId, TransactionType Type, decimal Quantity,
        decimal? UnitCost, bool UpdatesAverageCost, bool RevertsAverageCost, bool AdjustsReservation, long? ReversesTransactionId);

    private sealed record ProductRef(int ProductId, string Sku, string Name, bool IsActive, decimal AverageCost, bool HasTransactions);

    private sealed record WarehouseRef(int WarehouseId, string Code, string Name, bool IsActive);

    private sealed record References(Dictionary<int, ProductRef> Products, Dictionary<int, WarehouseRef> Warehouses);
}

/// <summary>Row returned by the conditional balance statements.</summary>
internal sealed class BalanceRow
{
    public decimal QuantityOnHand { get; set; }
    public decimal QuantityReserved { get; set; }
}
