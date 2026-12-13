using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Idempotency;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Application.Lookups;
using StockFlow.Application.Numbering;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Workflows;
using static StockFlow.Application.Adjustments.StockDocHelpers;

namespace StockFlow.Application.Adjustments;

/// <summary>
/// Stock adjustments (M4: S-23..S-25, BR-ADJ-01..07). Every stock change runs through <see cref="IPostingService"/>
/// inside <see cref="IPostingUnitOfWork.RunAsync{T}"/> (submit that posts, approve, reverse). See
/// docs/architecture/stockdocs-contracts.md for the contract.
/// </summary>
public sealed class StockAdjustmentService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IDocumentNumberService numbers,
    IBusinessClock clock,
    ISettingsService settings,
    IPostingService posting,
    IPostingUnitOfWork unitOfWork) : IStockAdjustmentService
{
    public const string EntityType = "StockAdjustment";
    private static Workflow<AdjustmentStatus> Flow => AdjustmentWorkflow.Instance;

    private static readonly Dictionary<string, string> SortAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["number"] = nameof(AdjustmentListItemDto.AdjustmentNumber), ["warehouse"] = nameof(AdjustmentListItemDto.WarehouseName),
        ["createdBy"] = nameof(AdjustmentListItemDto.CreatedByName), ["value"] = nameof(AdjustmentListItemDto.ValueOfChange),
    };

    // ------------------------------------------------------------------ queries

    public async Task<PagedResult<AdjustmentListItemDto>> ListAsync(AdjustmentFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        filter ??= new AdjustmentFilter();
        page = page with { Sort = MapSort(page.Sort, SortAliases) };
        var me = user.UserId ?? Guid.Empty;
        var q = db.StockAdjustments.AsNoTracking().InScope(user, a => a.WarehouseId);
        q = filter.Tab switch
        {
            AdjustmentListTab.AwaitingApproval => user.HasPermission(Permissions.AdjustmentsApprove)
                ? q.Where(a => a.Status == AdjustmentStatus.Submitted && a.CreatedBy != me && a.SubmittedBy != me)
                : q.Where(_ => false),
            AdjustmentListTab.MyDrafts => q.Where(a => a.Status == AdjustmentStatus.Draft && a.CreatedBy == me),
            _ => q,
        };
        if (filter.WarehouseId is { } wid) q = q.Where(a => a.WarehouseId == wid);
        if (filter.Reason is { } reason) q = q.Where(a => a.Reason == reason);
        if (filter.Status is { } status) q = q.Where(a => a.Status == status);
        if (filter.From is { } from)
        {
            var start = clock.StartOfBusinessDayUtc(from);
            q = q.Where(a => a.CreatedAt >= start);
        }
        if (filter.To is { } to)
        {
            var end = clock.StartOfBusinessDayUtc(to.AddDays(1));
            q = q.Where(a => a.CreatedAt < end);
        }
        if (page.SearchTerm is { } term)
            q = q.Where(a => a.AdjustmentNumber.Contains(term) || (a.Notes != null && a.Notes.Contains(term))
                             || a.Items.Any(i => i.Product!.Sku.Contains(term)));

        var rows = q.Select(a => new AdjustmentRow
        {
            StockAdjustmentId = a.StockAdjustmentId,
            AdjustmentNumber = a.AdjustmentNumber,
            CreatedAt = a.CreatedAt,
            WarehouseId = a.WarehouseId,
            WarehouseName = a.Warehouse!.Name,
            Reason = a.Reason,
            LineCount = a.Items.Count,
            Status = a.Status,
            CreatedByName = db.Users.Where(u => u.Id == a.CreatedBy).Select(u => u.FullName).FirstOrDefault() ?? "",
        });

        List<AdjustmentRow> items;
        int total;
        if (SortsBy(page.Sort, nameof(AdjustmentListItemDto.ValueOfChange), out var descending))
        {
            // The value depends on current on hand for unposted counted lines: computed in memory, then sorted and paged.
            var all = await rows.ToListAsync(cancellationToken);
            await FillValuesAsync(all, cancellationToken);
            var sorted = descending ? all.OrderByDescending(r => r.ValueOfChange) : all.OrderBy(r => r.ValueOfChange);
            total = all.Count;
            items = sorted.ThenByDescending(r => r.CreatedAt).Skip(page.Skip).Take(page.SafePageSize).ToList();
        }
        else
        {
            var result = await rows.ToPagedResultAsync(page, "-createdAt,-stockAdjustmentId", cancellationToken);
            items = result.Items.ToList();
            total = result.TotalCount;
            await FillValuesAsync(items, cancellationToken);
        }

        return new PagedResult<AdjustmentListItemDto>(items.Select(r => new AdjustmentListItemDto(r.StockAdjustmentId, r.AdjustmentNumber, r.CreatedAt,
            r.WarehouseId, r.WarehouseName, r.Reason, r.LineCount, r.ValueOfChange, r.Status, r.CreatedByName)).ToList(),
            page.SafePage, page.SafePageSize, total);
    }

    public async Task<AdjustmentDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var adjustment = await db.StockAdjustments.AsNoTracking().Include(a => a.Items)
            .Where(a => a.StockAdjustmentId == id).FirstOrNotFoundAsync(cancellationToken);
        guard.RequireWarehouse(adjustment.WarehouseId);
        return await ToDtoAsync(adjustment, cancellationToken);
    }

    public async Task<AdjustmentFormOptionsDto> GetFormOptionsAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        var s = await settings.GetAsync(cancellationToken);
        var reasons = AdjustmentRules.ReasonOrder
            .Where(r => r != AdjustmentReason.OpeningStock || user.HasPermission(Permissions.InventoryOpeningStock)).ToList();
        return new AdjustmentFormOptionsDto(reasons, s.AdjustmentApprovalThreshold, s.CurrencyCode);
    }

    public async Task<IReadOnlyList<AdjustmentProductOptionDto>> SearchProductsAsync(int warehouseId, string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        guard.RequireWarehouse(warehouseId);
        if (!await db.Warehouses.AnyAsync(w => w.WarehouseId == warehouseId, cancellationToken)) throw AppException.NotFound();
        var t = term?.Trim();
        var products = db.Products.AsNoTracking().Where(p => p.IsActive);
        if (!string.IsNullOrEmpty(t))
            products = products.Where(p => p.Sku.Contains(t) || p.Name.Contains(t) || (p.Barcode != null && p.Barcode == t));
        var rows = await products.OrderBy(p => p.Sku).Take(Math.Clamp(take, 1, 50))
            .Select(p => new
            {
                p.ProductId, p.Sku, p.Name, Unit = p.UnitOfMeasure!.Code, p.UnitOfMeasure.AllowsDecimal, p.AverageCost,
                Balance = db.InventoryBalances.Where(b => b.ProductId == p.ProductId && b.WarehouseId == warehouseId)
                    .Select(b => new { b.QuantityOnHand, b.QuantityReserved }).FirstOrDefault(),
                HasTransactions = db.StockTransactions.Any(x => x.ProductId == p.ProductId && x.WarehouseId == warehouseId),
            })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new AdjustmentProductOptionDto(r.ProductId, r.Sku, r.Name, r.Unit, r.AllowsDecimal,
            r.Balance?.QuantityOnHand ?? 0, (r.Balance?.QuantityOnHand ?? 0) - (r.Balance?.QuantityReserved ?? 0),
            AdjustmentRules.Average(r.AverageCost), r.HasTransactions)).ToList();
    }

    public async Task<AdjustmentPreviewDto> PreviewAsync(AdjustmentSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        ArgumentNullException.ThrowIfNull(request);
        var lines = new List<AdjustmentPreviewLineDto>();
        var evaluated = new List<(decimal? Change, decimal? Value)>();
        if (request.WarehouseId != 0)
        {
            guard.RequireWarehouse(request.WarehouseId);
            var productIds = request.Lines.Where(l => l is not null && l.ProductId > 0).Select(l => l.ProductId).Distinct().ToList();
            var products = await ProductsAsync(productIds, cancellationToken);
            var onHand = await OnHandAsync(request.WarehouseId, productIds, cancellationToken);
            foreach (var l in request.Lines)
            {
                if (l is null || !products.TryGetValue(l.ProductId, out var p)) continue;
                var current = onHand.GetValueOrDefault(p.ProductId);
                var e = AdjustmentRules.Evaluate(request.Reason, l.Mode, l.CountedQuantity, l.QuantityChange, l.UnitCost, p.Average, current);
                lines.Add(new AdjustmentPreviewLineDto(p.ProductId, current, e.Change, p.Average, e.CostRequired, e.Value));
                evaluated.Add((e.Change, e.Value));
            }
        }
        var (increase, decrease) = AdjustmentRules.Totals(evaluated);
        var threshold = (await settings.GetAsync(cancellationToken)).AdjustmentApprovalThreshold;
        var (requires, hint) = AdjustmentRules.Approval(request.Reason, evaluated.Select(e => e.Change), increase, threshold);
        return new AdjustmentPreviewDto
        {
            Lines = lines, IncreaseValue = increase, DecreaseValue = decrease, NetValue = increase + decrease,
            RequiresApproval = requires, ApprovalHint = hint,
        };
    }

    // ------------------------------------------------------------------ drafts

    public async Task<AdjustmentDto> CreateAsync(AdjustmentSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        ArgumentNullException.ThrowIfNull(request);
        var products = await ValidateAsync(request, cancellationToken);

        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var adjustment = new StockAdjustment
            {
                AdjustmentNumber = await numbers.NextAsync(DocumentType.ADJ, ct),
                WarehouseId = request.WarehouseId,
                Reason = request.Reason,
                Notes = Clean(request.Notes),
            };
            SyncItems(adjustment, request, products);
            db.StockAdjustments.Add(adjustment);
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, adjustment.StockAdjustmentId.ToString(Culture),
                $"{adjustment.AdjustmentNumber} created ({EnumDisplay.Label(adjustment.Reason)}, {adjustment.Items.Count} line(s))",
                new { adjustment.WarehouseId, adjustment.Reason, Lines = adjustment.Items.Count });
            await db.SaveChangesAsync(ct);
            return adjustment.StockAdjustmentId;
        }, cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task<AdjustmentDto> UpdateAsync(int id, AdjustmentSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        ArgumentNullException.ThrowIfNull(request);
        var adjustment = await LoadTrackedAsync(id, cancellationToken);
        adjustment.EnsureEditable();
        RequireOpeningStockPermission(adjustment.Reason);
        CheckVersion(db, adjustment, request.RowVersion);
        var products = await ValidateAsync(request, cancellationToken);

        adjustment.WarehouseId = request.WarehouseId;
        adjustment.Reason = request.Reason;
        adjustment.Notes = Clean(request.Notes);
        SyncItems(adjustment, request, products);
        db.Entry(adjustment).State = EntityState.Modified; // header always updated → row version checked even when only lines changed
        audit.WriteUpdate(adjustment, EntityType, id.ToString(Culture), $"{adjustment.AdjustmentNumber} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        var adjustment = await LoadTrackedAsync(id, cancellationToken);
        Flow.EnsureAllowed(adjustment.Status, DocumentActions.Delete);
        if (adjustment.CreatedBy != user.UserId || adjustment.SubmittedAt is not null)
            throw new AppException(ErrorCodes.Forbidden, "Only the creator can delete a draft that was never submitted.");
        CheckVersion(db, adjustment, rowVersion);
        db.StockAdjustments.Remove(adjustment);
        audit.Write(AuditActions.Delete, EntityType, id.ToString(Culture), $"{adjustment.AdjustmentNumber} deleted");
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ workflow

    public Task<AdjustmentDto> SubmitAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        return unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/stock-adjustments/{id}/submit",
            IdempotencyService.ComputeHash(new { id, rowVersion }), async ct =>
        {
            var adjustment = await LoadTrackedAsync(id, ct);
            Flow.EnsureAllowed(adjustment.Status, DocumentActions.Submit);
            RequireOpeningStockPermission(adjustment.Reason);
            CheckVersion(db, adjustment, rowVersion);
            if (adjustment.Items.Count == 0) throw AppException.Validation("lines", "Add at least one line.");

            var products = await ProductsAsync(adjustment.Items.Select(i => i.ProductId), ct);
            // BR-ADJ-02: on hand captured at submit (read under lock, consistent with a posting that follows).
            var balances = await posting.LockBalancesAsync(adjustment.Items.Select(i => new StockKey(i.ProductId, adjustment.WarehouseId)), ct);
            var evaluated = new List<(decimal? Change, decimal? Value)>();
            foreach (var item in adjustment.Items)
            {
                item.OnHandAtSubmit = balances[new StockKey(item.ProductId, adjustment.WarehouseId)].OnHand;
                var p = products[item.ProductId];
                var e = AdjustmentRules.Evaluate(adjustment.Reason, item.Mode, item.CountedQuantity, item.QuantityChange, item.UnitCost, p.Average, item.OnHandAtSubmit.Value);
                evaluated.Add((e.Change, e.Value));
            }
            var (increase, _) = AdjustmentRules.Totals(evaluated);
            var threshold = (await settings.GetAsync(ct)).AdjustmentApprovalThreshold;
            var (requires, _) = AdjustmentRules.Approval(adjustment.Reason, evaluated.Select(e => e.Change), increase, threshold);

            var now = clock.UtcNow;
            adjustment.Submit(user.RequireUserId(), now, requires);
            var key = id.ToString(Culture);
            if (requires)
            {
                audit.Write(AuditActions.Submit, EntityType, key, $"{adjustment.AdjustmentNumber} submitted for approval");
            }
            else
            {
                audit.Write(AuditActions.AutoApprove, EntityType, key, $"{adjustment.AdjustmentNumber} submitted and posted (no approval needed)");
                await PostDocumentAsync(adjustment, idempotencyKey, ct);
            }
            await db.SaveChangesAsync(ct);
            return await ToDtoAsync(adjustment, ct);
        }, cancellationToken);
    }

    public Task<AdjustmentDto> ApproveAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsApprove);
        return unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/stock-adjustments/{id}/approve",
            IdempotencyService.ComputeHash(new { id, rowVersion }), async ct =>
        {
            var adjustment = await LoadTrackedAsync(id, ct);
            Flow.EnsureAllowed(adjustment.Status, DocumentActions.Approve);
            CheckVersion(db, adjustment, rowVersion);
            adjustment.Approve(user.RequireUserId(), clock.UtcNow); // self_approval (BR-ADJ-04)
            audit.Write(AuditActions.Approve, EntityType, id.ToString(Culture), $"{adjustment.AdjustmentNumber} approved and posted");
            await PostDocumentAsync(adjustment, idempotencyKey, ct); // BR-ADJ-07: stock checked again now
            await db.SaveChangesAsync(ct);
            return await ToDtoAsync(adjustment, ct);
        }, cancellationToken);
    }

    public async Task<AdjustmentDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsApprove);
        var adjustment = await LoadTrackedAsync(id, cancellationToken);
        Flow.EnsureAllowed(adjustment.Status, DocumentActions.Reject);
        CheckVersion(db, adjustment, rowVersion);
        adjustment.Reject(user.RequireUserId(), clock.UtcNow, reason);
        foreach (var item in adjustment.Items) item.OnHandAtSubmit = null;
        audit.Write(AuditActions.Reject, EntityType, id.ToString(Culture), $"{adjustment.AdjustmentNumber} rejected: {adjustment.RejectedReason}",
            new { reason = adjustment.RejectedReason });
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task<AdjustmentDto> CancelAsync(int id, string? reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.AdjustmentsCreate);
        var adjustment = await LoadTrackedAsync(id, cancellationToken);
        Flow.EnsureAllowed(adjustment.Status, DocumentActions.Cancel);
        CheckVersion(db, adjustment, rowVersion);
        var why = OptionalReason(reason, "reason");
        adjustment.Cancel(user.RequireUserId(), clock.UtcNow);
        audit.Write(AuditActions.Cancel, EntityType, id.ToString(Culture),
            why is null ? $"{adjustment.AdjustmentNumber} cancelled" : $"{adjustment.AdjustmentNumber} cancelled: {why}", new { reason = why });
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public Task<AdjustmentDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ReversalsPost);
        return unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/stock-adjustments/{id}/reverse",
            IdempotencyService.ComputeHash(new { id, reason, rowVersion }), async ct =>
        {
            var adjustment = await LoadTrackedAsync(id, ct);
            Flow.EnsureAllowed(adjustment.Status, DocumentActions.Reverse);
            CheckVersion(db, adjustment, rowVersion);
            adjustment.Reverse(user.RequireUserId(), clock.UtcNow, reason);
            audit.Write(AuditActions.Reverse, EntityType, id.ToString(Culture), $"{adjustment.AdjustmentNumber} reversed: {adjustment.ReverseReason}",
                new { reason = adjustment.ReverseReason });
            // Nothing was posted when every counted line matched on hand exactly; then there is nothing to offset.
            if (await posting.FindPostingAsync(PostingSourceType.StockAdjustment, id, cancellationToken: ct) is not null)
            {
                await posting.ReverseAsync(new ReversalRequest
                {
                    SourceType = PostingSourceType.StockAdjustment, SourceId = id, IdempotencyKey = idempotencyKey,
                    DocumentNumber = adjustment.AdjustmentNumber,
                }, ct);
            }
            await db.SaveChangesAsync(ct);
            return await ToDtoAsync(adjustment, ct);
        }, cancellationToken);
    }

    // ------------------------------------------------------------------ posting

    /// <summary>
    /// Posts the adjustment through the engine (BR-ADJ-02/05/06/07). Counted lines: change = counted − on hand read
    /// under lock now. Increases at current average, or the entered cost (which sets the average) when the product
    /// has none yet; Opening Stock at the entered cost, updating the average. Decreases are checked by the engine.
    /// </summary>
    internal async Task PostDocumentAsync(StockAdjustment adjustment, Guid idempotencyKey, CancellationToken ct)
    {
        var items = adjustment.Items.OrderBy(i => i.StockAdjustmentItemId).ToList();
        var keys = items.Select(i => new StockKey(i.ProductId, adjustment.WarehouseId)).ToList();
        var balances = await posting.LockBalancesAsync(keys, ct);
        var products = await ProductsAsync(items.Select(i => i.ProductId), ct);
        var opening = adjustment.Reason == AdjustmentReason.OpeningStock;
        var withTransactions = opening ? await ProductsWithTransactionsAsync(adjustment.WarehouseId, items.Select(i => i.ProductId), ct) : [];

        var v = new ValidationBuilder();
        var lines = new List<PostingLine>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var p = products[item.ProductId];
            var onHand = balances[new StockKey(item.ProductId, adjustment.WarehouseId)].OnHand;
            var change = item.Mode == AdjustmentLineMode.Counted ? (item.CountedQuantity ?? 0) - onHand : item.QuantityChange ?? 0;
            var field = item.Mode == AdjustmentLineMode.Counted ? "countedQuantity" : "quantityChange";
            item.PostedQuantityChange = change;

            if (opening)
            {
                if (withTransactions.Contains(item.ProductId))
                    v.Add($"lines[{index}].productId", $"{p.Sku} already has transactions at this warehouse; opening stock is not allowed.");
                if (change <= 0) v.Add($"lines[{index}].{field}", "Opening stock can only increase stock.");
                if (item.UnitCost is null) v.Add($"lines[{index}].unitCost", "Enter a unit cost for opening stock.");
                if (v.HasErrors) continue;
                lines.Add(Line(item, adjustment.WarehouseId, TransactionType.OpeningStock, change, item.UnitCost, updatesAverage: true));
            }
            else if (change > 0)
            {
                if (p.Average is null)
                {
                    if (item.UnitCost is null) { v.Add($"lines[{index}].unitCost", "Enter a unit cost: this product has no average cost yet."); continue; }
                    lines.Add(Line(item, adjustment.WarehouseId, TransactionType.AdjustmentIncrease, change, item.UnitCost, updatesAverage: true)); // BR-ADJ-05
                }
                else
                {
                    lines.Add(Line(item, adjustment.WarehouseId, TransactionType.AdjustmentIncrease, change, null, updatesAverage: false)); // BR-COST-02
                }
            }
            else if (change < 0)
            {
                lines.Add(Line(item, adjustment.WarehouseId, TransactionType.AdjustmentDecrease, change, null, updatesAverage: false));
            }
        }
        v.ThrowIfAny();

        if (lines.Count == 0) return; // every counted line already matches on hand: nothing to post
        var result = await posting.PostAsync(new PostingRequest
        {
            SourceType = PostingSourceType.StockAdjustment,
            SourceId = adjustment.StockAdjustmentId,
            IdempotencyKey = idempotencyKey,
            DocumentNumber = adjustment.AdjustmentNumber,
            Lines = lines,
        }, ct);
        foreach (var item in items.Where(i => i.PostedQuantityChange is not 0))
            item.UnitCost = result.LineFor(item.StockAdjustmentItemId).UnitCost;
    }

    private static PostingLine Line(StockAdjustmentItem item, int warehouseId, TransactionType type, decimal quantity, decimal? unitCost, bool updatesAverage) => new()
    {
        SourceLineId = item.StockAdjustmentItemId,
        ProductId = item.ProductId,
        WarehouseId = warehouseId,
        TransactionType = type,
        Quantity = quantity,
        UnitCost = unitCost,
        UpdatesAverageCost = updatesAverage,
    };

    // ------------------------------------------------------------------ validation and lines

    /// <summary>BR-ADJ-01/02/05/06 for a create/update body. Returns the products of the lines.</summary>
    private async Task<Dictionary<int, ProductInfo>> ValidateAsync(AdjustmentSaveRequest request, CancellationToken ct)
    {
        RequireOpeningStockPermission(request.Reason);
        var v = new ValidationBuilder();
        var lines = request.Lines ?? [];

        if (request.WarehouseId <= 0) v.Add("warehouseId", "Choose a warehouse.");
        else
        {
            guard.RequireWarehouse(request.WarehouseId); // out of scope → 404 (BR-ADJ-01)
            var warehouse = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == request.WarehouseId)
                .Select(w => new { w.Name, w.IsActive }).FirstOrDefaultAsync(ct);
            if (warehouse is null) v.Add("warehouseId", "Choose an active warehouse.");
            else if (!warehouse.IsActive) throw AppException.InactiveReference(warehouse.Name, "warehouseId");
        }
        if (!Enum.IsDefined(request.Reason)) v.Add("reason", "Choose a reason.");
        if (request.Reason == AdjustmentReason.Other && string.IsNullOrWhiteSpace(request.Notes)) v.Add("notes", "A note is required for reason Other.");
        v.MaxLength(request.Notes, "notes", "Notes", 1000);
        if (lines.Count == 0) v.Add("lines", "Add at least one line.");

        var products = await ProductsAsync(lines.Where(l => l is not null && l.ProductId > 0).Select(l => l.ProductId), ct);
        var opening = request.Reason == AdjustmentReason.OpeningStock;
        var withTransactions = opening && request.WarehouseId > 0
            ? await ProductsWithTransactionsAsync(request.WarehouseId, products.Keys, ct) : [];
        var onHand = opening && request.WarehouseId > 0 ? await OnHandAsync(request.WarehouseId, products.Keys, ct) : [];
        var seen = new HashSet<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l is null || !products.TryGetValue(l.ProductId, out var p)) { v.Add($"lines[{i}].productId", "Choose a product."); continue; }
            if (!p.IsActive) throw AppException.InactiveReference($"{p.Sku} {p.Name}", $"lines[{i}].productId");
            if (!seen.Add(p.ProductId)) v.Add($"lines[{i}].productId", $"{p.Sku} is already on this adjustment.");
            if (!Enum.IsDefined(l.Mode)) { v.Add($"lines[{i}].mode", "Choose counted quantity or change."); continue; }
            if (l.Mode == AdjustmentLineMode.Counted)
            {
                if (l.CountedQuantity is not { } c) v.Add($"lines[{i}].countedQuantity", "Enter the counted quantity.");
                else v.Quantity(c, $"lines[{i}].countedQuantity", p.AllowsDecimal, allowZero: true);
            }
            else
            {
                if (l.QuantityChange is not { } c || c == 0) v.Add($"lines[{i}].quantityChange", "Enter a change other than 0.");
                else v.Quantity(Math.Abs(c), $"lines[{i}].quantityChange", p.AllowsDecimal);
            }
            var costRequired = AdjustmentRules.UnitCostRequired(request.Reason, p.Average);
            if (l.UnitCost is { } cost) v.Price(cost, $"lines[{i}].unitCost", "Unit cost");
            else if (costRequired)
                v.Add($"lines[{i}].unitCost", opening ? "Enter a unit cost for opening stock." : "Enter a unit cost: this product has no average cost yet.");

            if (opening)
            {
                if (withTransactions.Contains(p.ProductId))
                    v.Add($"lines[{i}].productId", $"{p.Sku} already has transactions at this warehouse; opening stock is not allowed.");
                var change = l.Mode == AdjustmentLineMode.Counted ? l.CountedQuantity - onHand.GetValueOrDefault(p.ProductId) : l.QuantityChange;
                if (change is <= 0)
                    v.Add($"lines[{i}].{(l.Mode == AdjustmentLineMode.Counted ? "countedQuantity" : "quantityChange")}", "Opening stock can only increase stock.");
            }
        }
        v.ThrowIfAny();
        return products;
    }

    /// <summary>Replaces the lines with the request's (matched by product so ids stay stable).</summary>
    private static void SyncItems(StockAdjustment adjustment, AdjustmentSaveRequest request, Dictionary<int, ProductInfo> products)
    {
        var wanted = request.Lines.ToDictionary(l => l.ProductId);
        adjustment.Items.RemoveAll(i => !wanted.ContainsKey(i.ProductId));
        foreach (var l in request.Lines)
        {
            var item = adjustment.Items.FirstOrDefault(i => i.ProductId == l.ProductId);
            if (item is null)
            {
                item = new StockAdjustmentItem { ProductId = l.ProductId };
                adjustment.Items.Add(item);
            }
            item.Mode = l.Mode;
            item.CountedQuantity = l.Mode == AdjustmentLineMode.Counted ? l.CountedQuantity : null;
            item.QuantityChange = l.Mode == AdjustmentLineMode.Change ? l.QuantityChange : null;
            item.UnitCost = AdjustmentRules.UnitCostRequired(request.Reason, products[l.ProductId].Average) ? l.UnitCost : null;
            item.OnHandAtSubmit = null;
            item.PostedQuantityChange = null;
        }
    }

    private void RequireOpeningStockPermission(AdjustmentReason reason)
    {
        if (reason == AdjustmentReason.OpeningStock) guard.Require(Permissions.InventoryOpeningStock);
    }

    private async Task<StockAdjustment> LoadTrackedAsync(int id, CancellationToken ct)
    {
        var adjustment = await db.StockAdjustments.Include(a => a.Items)
            .Where(a => a.StockAdjustmentId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(adjustment.WarehouseId);
        return adjustment;
    }

    // ------------------------------------------------------------------ reads

    internal sealed record ProductInfo(int ProductId, string Sku, string Name, string UnitCode, bool AllowsDecimal, decimal AverageCost, bool IsActive)
    {
        public decimal? Average => AdjustmentRules.Average(AverageCost);
    }

    private async Task<Dictionary<int, ProductInfo>> ProductsAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Products.AsNoTracking().Where(p => list.Contains(p.ProductId))
            .Select(p => new ProductInfo(p.ProductId, p.Sku, p.Name, p.UnitOfMeasure!.Code, p.UnitOfMeasure.AllowsDecimal, p.AverageCost, p.IsActive))
            .ToDictionaryAsync(p => p.ProductId, ct);
    }

    private async Task<Dictionary<int, decimal>> OnHandAsync(int warehouseId, IEnumerable<int> productIds, CancellationToken ct)
    {
        var list = productIds.Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == warehouseId && list.Contains(b.ProductId))
            .ToDictionaryAsync(b => b.ProductId, b => b.QuantityOnHand, ct);
    }

    private async Task<HashSet<int>> ProductsWithTransactionsAsync(int warehouseId, IEnumerable<int> productIds, CancellationToken ct)
    {
        var list = productIds.Distinct().ToList();
        if (list.Count == 0) return [];
        return (await db.StockTransactions.AsNoTracking().Where(t => t.WarehouseId == warehouseId && list.Contains(t.ProductId))
            .Select(t => t.ProductId).Distinct().ToListAsync(ct)).ToHashSet();
    }

    /// <summary>Value of change per list row (Σ rounded line values; posted value once posted).</summary>
    private async Task FillValuesAsync(List<AdjustmentRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var ids = rows.Select(r => r.StockAdjustmentId).ToList();
        var items = await db.StockAdjustmentItems.AsNoTracking().Where(i => ids.Contains(i.StockAdjustmentId))
            .Select(i => new { i.StockAdjustmentId, i.ProductId, i.Mode, i.CountedQuantity, i.QuantityChange, i.OnHandAtSubmit, i.PostedQuantityChange, i.UnitCost, i.Product!.AverageCost })
            .ToListAsync(ct);
        var productIds = items.Select(i => i.ProductId).Distinct().ToList();
        var warehouseIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var balances = await db.InventoryBalances.AsNoTracking()
            .Where(b => productIds.Contains(b.ProductId) && warehouseIds.Contains(b.WarehouseId))
            .Select(b => new { b.ProductId, b.WarehouseId, b.QuantityOnHand })
            .ToDictionaryAsync(b => (b.ProductId, b.WarehouseId), b => b.QuantityOnHand, ct);
        var byId = items.ToLookup(i => i.StockAdjustmentId);
        foreach (var row in rows)
        {
            var values = byId[row.StockAdjustmentId].Select(i =>
            {
                var average = AdjustmentRules.Average(i.AverageCost);
                if (i.PostedQuantityChange is { } posted) return (Change: (decimal?)posted, Value: (decimal?)Round2(posted * (i.UnitCost ?? average ?? 0)));
                var e = AdjustmentRules.Evaluate(row.Reason, i.Mode, i.CountedQuantity, i.QuantityChange, i.UnitCost, average,
                    i.OnHandAtSubmit ?? balances.GetValueOrDefault((i.ProductId, row.WarehouseId)));
                return (e.Change, e.Value);
            });
            var (increase, decrease) = AdjustmentRules.Totals(values);
            row.ValueOfChange = increase + decrease;
        }
    }

    private async Task<AdjustmentDto> LoadDtoAsync(int id, CancellationToken ct)
    {
        var adjustment = await db.StockAdjustments.AsNoTracking().Include(a => a.Items)
            .Where(a => a.StockAdjustmentId == id).FirstOrNotFoundAsync(ct);
        return await ToDtoAsync(adjustment, ct);
    }

    private async Task<AdjustmentDto> ToDtoAsync(StockAdjustment a, CancellationToken ct)
    {
        var warehouse = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == a.WarehouseId)
            .Select(w => new WarehouseRefDto(w.WarehouseId, w.Code, w.Name)).FirstAsync(ct);
        var products = await ProductsAsync(a.Items.Select(i => i.ProductId), ct);
        var onHand = await OnHandAsync(a.WarehouseId, products.Keys, ct);
        var showStock = user.HasPermission(Permissions.InventoryView);
        var isDraft = a.Status == AdjustmentStatus.Draft;
        var reject = isDraft && a.RejectedReason is not null ? await LatestRejectAsync(db, EntityType, a.StockAdjustmentId, ct) : default;
        var names = await UserNamesAsync(db, [a.CreatedBy, a.SubmittedBy, a.ApprovedBy, a.CancelledBy, a.ReversedBy, reject.UserId], ct);

        var lines = new List<AdjustmentLineDto>();
        var evaluated = new List<(decimal? Change, decimal? Value)>();
        foreach (var item in a.Items.OrderBy(i => i.StockAdjustmentItemId))
        {
            var p = products[item.ProductId];
            var current = onHand.GetValueOrDefault(item.ProductId);
            decimal? change, value;
            if (item.PostedQuantityChange is { } posted)
            {
                change = posted;
                value = Round2(posted * (item.UnitCost ?? p.Average ?? 0));
            }
            else
            {
                var e = AdjustmentRules.Evaluate(a.Reason, item.Mode, item.CountedQuantity, item.QuantityChange, item.UnitCost, p.Average, item.OnHandAtSubmit ?? current);
                change = e.Change;
                value = e.Value;
            }
            evaluated.Add((change, value));
            lines.Add(new AdjustmentLineDto
            {
                StockAdjustmentItemId = item.StockAdjustmentItemId,
                ProductId = p.ProductId,
                Sku = p.Sku,
                ProductName = p.Name,
                UnitCode = p.UnitCode,
                AllowsDecimal = p.AllowsDecimal,
                Mode = item.Mode,
                CountedQuantity = item.CountedQuantity,
                QuantityChange = item.QuantityChange,
                OnHandAtSubmit = item.OnHandAtSubmit,
                CurrentOnHand = showStock ? current : null,
                OnHandMoved = a.Status == AdjustmentStatus.Submitted && item.OnHandAtSubmit is { } atSubmit && atSubmit != current,
                PostedQuantityChange = item.PostedQuantityChange,
                ResultingChange = change ?? 0,
                AverageCost = p.Average,
                UnitCost = item.UnitCost,
                UnitCostRequired = item.PostedQuantityChange is null && AdjustmentRules.UnitCostRequired(a.Reason, p.Average),
                Value = value ?? 0,
            });
        }
        var (increase, decrease) = AdjustmentRules.Totals(evaluated);
        var requires = false;
        string? hint = null;
        if (a.Status is AdjustmentStatus.Draft or AdjustmentStatus.Submitted)
        {
            var threshold = (await settings.GetAsync(ct)).AdjustmentApprovalThreshold;
            (requires, hint) = AdjustmentRules.Approval(a.Reason, evaluated.Select(e => e.Change), increase, threshold);
        }

        return new AdjustmentDto
        {
            StockAdjustmentId = a.StockAdjustmentId,
            AdjustmentNumber = a.AdjustmentNumber,
            Warehouse = warehouse,
            Reason = a.Reason,
            Notes = a.Notes,
            Status = a.Status,
            CreatedAt = a.CreatedAt,
            CreatedByName = names.Name(a.CreatedBy) ?? "",
            SubmittedAt = a.SubmittedAt,
            SubmittedByName = names.Name(a.SubmittedBy),
            ApprovedAt = a.ApprovedAt,
            ApprovedByName = names.Name(a.ApprovedBy),
            PostedAt = a.PostedAt,
            RejectedReason = isDraft ? a.RejectedReason : null,
            RejectedByName = reject.UserId is not null ? names.Name(reject.UserId) : reject.UserName,
            RejectedAt = reject.At,
            CancelledAt = a.CancelledAt,
            CancelledByName = names.Name(a.CancelledBy),
            ReversedAt = a.ReversedAt,
            ReversedByName = names.Name(a.ReversedBy),
            ReverseReason = a.ReverseReason,
            Lines = lines,
            IncreaseValue = increase,
            DecreaseValue = decrease,
            NetValue = increase + decrease,
            RequiresApproval = requires,
            ApprovalReason = hint,
            OnHandHasMoved = lines.Any(l => l.OnHandMoved),
            AllowedActions = Actions(a),
            RowVersion = a.RowVersion,
        };
    }

    private IReadOnlyList<string> Actions(StockAdjustment a)
    {
        var me = user.UserId;
        var openingOk = a.Reason != AdjustmentReason.OpeningStock || user.HasPermission(Permissions.InventoryOpeningStock);
        var creatorOrSubmitter = me is not null && (a.CreatedBy == me || a.SubmittedBy == me);
        return AllowedActions.For(Flow, a.Status, user, user.CanAccessWarehouse(a.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.AdjustmentsCreate, () => openingOk)
            .Add(DocumentActions.Delete, Permissions.AdjustmentsCreate, () => me is not null && a.CreatedBy == me && a.SubmittedAt is null)
            .Add(DocumentActions.Submit, Permissions.AdjustmentsCreate, () => openingOk)
            .Add(DocumentActions.Approve, Permissions.AdjustmentsApprove, () => !creatorOrSubmitter)
            .Add(DocumentActions.Reject, Permissions.AdjustmentsApprove, () => !creatorOrSubmitter)
            .Add(DocumentActions.Cancel, Permissions.AdjustmentsCreate)
            .Add(DocumentActions.Reverse, Permissions.ReversalsPost)
            .Build();
    }

    /// <summary>List projection (property names = list DTO names so sort fields match).</summary>
    private sealed class AdjustmentRow
    {
        public int StockAdjustmentId { get; set; }
        public string AdjustmentNumber { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public int WarehouseId { get; set; }
        public string WarehouseName { get; set; } = "";
        public AdjustmentReason Reason { get; set; }
        public int LineCount { get; set; }
        public decimal ValueOfChange { get; set; }
        public AdjustmentStatus Status { get; set; }
        public string CreatedByName { get; set; } = "";
    }
}
