using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;
using StockFlow.Web.Services;

namespace StockFlow.Web.Mocks.StockDocs;

/// <summary>
/// In-memory <see cref="IStockAdjustmentService"/> (UI-R1). Imitates BR-ADJ-01..07 closely enough to review the
/// screens: permission + scope checks, workflow transitions (invalid_transition), no self-approval, approval rule,
/// posting against in-memory balances (insufficient_stock), row versions and Idempotency-Key replays.
/// </summary>
public sealed class MockStockAdjustmentService(MockStockDocsStore store, ICurrentUser user, IBusinessClock clock, ISettingsService settings)
    : IStockAdjustmentService
{
    private static Workflow<AdjustmentStatus> Flow => AdjustmentWorkflow.Instance;

    private static readonly AdjustmentReason[] ReasonOrder =
    [
        AdjustmentReason.CountCorrection, AdjustmentReason.Damaged, AdjustmentReason.Expired, AdjustmentReason.LostOrStolen,
        AdjustmentReason.Found, AdjustmentReason.CustomerReturn, AdjustmentReason.SupplierReturn, AdjustmentReason.Other,
        AdjustmentReason.OpeningStock,
    ];

    public Task<PagedResult<AdjustmentListItemDto>> ListAsync(AdjustmentFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        Require(Permissions.InventoryView);
        lock (store.Sync)
        {
            IEnumerable<MockAdjustment> q = store.Adjustments.Where(a => InScope(a.Warehouse));
            q = filter.Tab switch
            {
                AdjustmentListTab.AwaitingApproval => q.Where(a => a.Status == AdjustmentStatus.Submitted
                    && user.HasPermission(Permissions.AdjustmentsApprove) && !IsCreatorOrSubmitter(a)),
                AdjustmentListTab.MyDrafts => q.Where(a => a.Status == AdjustmentStatus.Draft && IsMe(a.CreatedBy)),
                _ => q,
            };
            if (filter.WarehouseId is { } wid) q = q.Where(a => store.Warehouse(a.Warehouse).Id == wid);
            if (filter.Reason is { } reason) q = q.Where(a => a.Reason == reason);
            if (filter.Status is { } status) q = q.Where(a => a.Status == status);
            if (filter.From is { } from) q = q.Where(a => clock.ToBusinessDate(a.CreatedAt) >= from);
            if (filter.To is { } to) q = q.Where(a => clock.ToBusinessDate(a.CreatedAt) <= to);
            if (page.SearchTerm is { } term)
                q = q.Where(a => a.Number.Contains(term, StringComparison.OrdinalIgnoreCase)
                                 || (a.Notes?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                                 || a.Lines.Any(l => store.Product(l.ProductId)?.Sku.Contains(term, StringComparison.OrdinalIgnoreCase) == true));

            var threshold = Threshold();
            var rows = q.Select(a => new AdjustmentListItemDto(a.Id, a.Number, a.CreatedAt, store.Warehouse(a.Warehouse).Id,
                store.Warehouse(a.Warehouse).Name, a.Reason, a.Lines.Count, Totals(a, threshold).Net, a.Status, a.CreatedBy.Name));
            rows = MockSort.Apply(rows, page.Sort, r => r.CreatedAt, new()
            {
                ["adjustmentnumber"] = r => r.AdjustmentNumber, ["number"] = r => r.AdjustmentNumber, ["createdat"] = r => r.CreatedAt,
                ["warehousename"] = r => r.WarehouseName, ["warehouse"] = r => r.WarehouseName, ["reason"] = r => r.Reason.ToString(),
                ["linecount"] = r => r.LineCount, ["valueofchange"] = r => r.ValueOfChange, ["status"] = r => r.Status,
                ["createdbyname"] = r => r.CreatedByName,
            });
            var list = rows.ToList();
            return Task.FromResult(new PagedResult<AdjustmentListItemDto>(
                list.Skip(page.Skip).Take(page.SafePageSize).ToList(), page.SafePage, page.SafePageSize, list.Count));
        }
    }

    public Task<AdjustmentDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.InventoryView);
        lock (store.Sync) return Task.FromResult(ToDto(Find(id)));
    }

    public async Task<AdjustmentFormOptionsDto> GetFormOptionsAsync(CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        var currency = await Currency(cancellationToken);
        var reasons = ReasonOrder.Where(r => r != AdjustmentReason.OpeningStock || user.HasPermission(Permissions.InventoryOpeningStock)).ToList();
        return new AdjustmentFormOptionsDto(reasons, Threshold(), currency);
    }

    public Task<IReadOnlyList<AdjustmentProductOptionDto>> SearchProductsAsync(int warehouseId, string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        lock (store.Sync)
        {
            var wh = WarehouseInScope(warehouseId);
            var t = term?.Trim();
            IReadOnlyList<AdjustmentProductOptionDto> items = store.Products
                .Where(p => string.IsNullOrEmpty(t) || p.Sku.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(t, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Sku).Take(Math.Clamp(take, 1, 50))
                .Select(p => new AdjustmentProductOptionDto(p.Id, p.Sku, p.Name, p.Unit, p.AllowsDecimal, store.OnHand(wh.Code, p.Id),
                    store.Available(wh.Code, p.Id), p.AverageCost, store.Balances.TryGetValue((wh.Code, p.Id), out var b) && b.HasTransactions))
                .ToList();
            return Task.FromResult(items);
        }
    }

    public Task<AdjustmentPreviewDto> PreviewAsync(AdjustmentSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        lock (store.Sync)
        {
            var wh = request.WarehouseId == 0 ? null : WarehouseInScope(request.WarehouseId);
            var lines = new List<AdjustmentPreviewLineDto>();
            var evaluated = new List<(decimal? Change, decimal? Value)>();
            foreach (var l in request.Lines)
            {
                var p = store.Product(l.ProductId);
                if (p is null || wh is null) continue;
                var onHand = store.OnHand(wh.Code, p.Id);
                var e = Evaluate(p, request.Reason, l.Mode, l.CountedQuantity, l.QuantityChange, l.UnitCost, onHand);
                lines.Add(new AdjustmentPreviewLineDto(p.Id, onHand, e.Change, p.AverageCost, e.CostRequired, e.Value));
                evaluated.Add((e.Change, e.Value));
            }
            var (inc, dec) = Sum(evaluated);
            var (requires, hint) = Approval(request.Reason, evaluated, inc, Threshold());
            return Task.FromResult(new AdjustmentPreviewDto
            {
                Lines = lines, IncreaseValue = inc, DecreaseValue = dec, NetValue = inc + dec, RequiresApproval = requires, ApprovalHint = hint,
            });
        }
    }

    public Task<AdjustmentDto> CreateAsync(AdjustmentSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        lock (store.Sync)
        {
            var wh = Validate(request);
            var now = clock.UtcNow;
            var adjustment = new MockAdjustment
            {
                Id = store.Adjustments.Select(a => a.Id).DefaultIfEmpty(0).Max() + 1,
                Number = store.NextNumber("ADJ", store.Adjustments.Select(a => a.Number), clock.Today.Year),
                Warehouse = wh.Code, Reason = request.Reason, Notes = Clean(request.Notes), CreatedAt = now, CreatedBy = Me(),
                Lines = BuildLines(request),
            };
            store.Adjustments.Add(adjustment);
            return Task.FromResult(ToDto(adjustment));
        }
    }

    public Task<AdjustmentDto> UpdateAsync(int id, AdjustmentSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        lock (store.Sync)
        {
            var a = Find(id);
            Flow.EnsureAllowed(a.Status, DocumentActions.Edit);
            RequireOpeningStockPermission(a.Reason);
            a.EnsureVersion(request.RowVersion);
            var wh = Validate(request);
            a.Warehouse = wh.Code;
            a.Reason = request.Reason;
            a.Notes = Clean(request.Notes);
            a.Lines = BuildLines(request);
            a.Touch();
            return Task.FromResult(ToDto(a));
        }
    }

    public Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        lock (store.Sync)
        {
            var a = Find(id);
            Flow.EnsureAllowed(a.Status, DocumentActions.Delete);
            if (!IsMe(a.CreatedBy) || a.SubmittedAt is not null) throw AppException.Forbidden();
            a.EnsureVersion(rowVersion);
            store.Adjustments.Remove(a);
        }
        return Task.CompletedTask;
    }

    public Task<AdjustmentDto> SubmitAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        lock (store.Sync)
        {
            var body = new { id, rowVersion };
            if (store.TryReplay<AdjustmentDto>(idempotencyKey, "adjustment.submit", Me().Email, body, out var replay)) return Task.FromResult(replay!);
            var a = Find(id);
            Flow.EnsureAllowed(a.Status, DocumentActions.Submit);
            RequireOpeningStockPermission(a.Reason);
            a.EnsureVersion(rowVersion);
            var now = clock.UtcNow;
            foreach (var l in a.Lines) l.OnHandAtSubmit = store.OnHand(a.Warehouse, l.ProductId);
            var evaluated = a.Lines.Select(l => Evaluate(store.Product(l.ProductId)!, a.Reason, l.Mode, l.CountedQuantity, l.QuantityChange, l.UnitCost, l.OnHandAtSubmit!.Value))
                .Select(e => (e.Change, e.Value)).ToList();
            var (inc, _) = Sum(evaluated);
            var (requires, _) = Approval(a.Reason, evaluated, inc, Threshold());
            if (!requires) Post(a, now);
            a.SubmittedAt = now;
            a.SubmittedBy = Me();
            a.RejectedReason = null;
            a.RejectedBy = null;
            a.RejectedAt = null;
            a.Status = requires ? AdjustmentStatus.Submitted : AdjustmentStatus.Posted;
            a.Touch();
            var dto = ToDto(a);
            store.SaveReplay(idempotencyKey, "adjustment.submit", Me().Email, body, dto);
            return Task.FromResult(dto);
        }
    }

    public Task<AdjustmentDto> ApproveAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsApprove);
        lock (store.Sync)
        {
            var body = new { id, rowVersion };
            if (store.TryReplay<AdjustmentDto>(idempotencyKey, "adjustment.approve", Me().Email, body, out var replay)) return Task.FromResult(replay!);
            var a = Find(id);
            Flow.EnsureAllowed(a.Status, DocumentActions.Approve);
            if (IsCreatorOrSubmitter(a)) throw DomainException.SelfApproval(Flow.DocumentType);
            a.EnsureVersion(rowVersion);
            var now = clock.UtcNow;
            Post(a, now);
            a.ApprovedAt = now;
            a.ApprovedBy = Me();
            a.Status = AdjustmentStatus.Posted;
            a.Touch();
            var dto = ToDto(a);
            store.SaveReplay(idempotencyKey, "adjustment.approve", Me().Email, body, dto);
            return Task.FromResult(dto);
        }
    }

    public Task<AdjustmentDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsApprove);
        lock (store.Sync)
        {
            var a = Find(id);
            Flow.EnsureAllowed(a.Status, DocumentActions.Reject);
            if (IsCreatorOrSubmitter(a)) throw DomainException.SelfApproval(Flow.DocumentType);
            a.EnsureVersion(rowVersion);
            a.RejectedReason = RequireReason(reason);
            a.RejectedBy = Me();
            a.RejectedAt = clock.UtcNow;
            a.Status = AdjustmentStatus.Draft;
            foreach (var l in a.Lines) l.OnHandAtSubmit = null;
            a.Touch();
            return Task.FromResult(ToDto(a));
        }
    }

    public Task<AdjustmentDto> CancelAsync(int id, string? reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.AdjustmentsCreate);
        lock (store.Sync)
        {
            var a = Find(id);
            Flow.EnsureAllowed(a.Status, DocumentActions.Cancel);
            a.EnsureVersion(rowVersion);
            a.CancelledAt = clock.UtcNow;
            a.CancelledBy = Me();
            a.Status = AdjustmentStatus.Cancelled;
            a.Touch();
            return Task.FromResult(ToDto(a));
        }
    }

    public Task<AdjustmentDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.ReversalsPost);
        lock (store.Sync)
        {
            var body = new { id, reason, rowVersion };
            if (store.TryReplay<AdjustmentDto>(idempotencyKey, "adjustment.reverse", Me().Email, body, out var replay)) return Task.FromResult(replay!);
            var a = Find(id);
            Flow.EnsureAllowed(a.Status, DocumentActions.Reverse);
            a.EnsureVersion(rowVersion);
            var why = RequireReason(reason);
            // The reversal must itself satisfy BR-INV-04: undoing an increase needs that stock to still be available.
            var shortages = a.Lines.Where(l => (l.PostedQuantityChange ?? 0) > 0 && store.Available(a.Warehouse, l.ProductId) < l.PostedQuantityChange)
                .Select(l => Shortage(a.Warehouse, l.ProductId, l.PostedQuantityChange!.Value, l.Id)).ToList();
            if (shortages.Count > 0) throw AppException.InsufficientStock(shortages);
            foreach (var l in a.Lines)
            {
                var b = store.Balance(a.Warehouse, l.ProductId);
                b.OnHand -= l.PostedQuantityChange ?? 0;
            }
            a.ReverseReason = why;
            a.ReversedAt = clock.UtcNow;
            a.ReversedBy = Me();
            a.Status = AdjustmentStatus.Reversed;
            a.Touch();
            var dto = ToDto(a);
            store.SaveReplay(idempotencyKey, "adjustment.reverse", Me().Email, body, dto);
            return Task.FromResult(dto);
        }
    }

    // ---------------------------------------------------------------- posting and rules

    /// <summary>Posting (BR-ADJ-02/05/07): counted lines use on hand at this moment; decreases checked against available.</summary>
    private void Post(MockAdjustment a, DateTime now)
    {
        var changes = a.Lines.Select(l =>
        {
            var onHand = store.OnHand(a.Warehouse, l.ProductId);
            var change = l.Mode == AdjustmentLineMode.Counted ? (l.CountedQuantity ?? 0) - onHand : l.QuantityChange ?? 0;
            return (Line: l, Change: change);
        }).ToList();
        var shortages = changes.Where(c => c.Change < 0 && store.Available(a.Warehouse, c.Line.ProductId) < -c.Change)
            .Select(c => Shortage(a.Warehouse, c.Line.ProductId, -c.Change, c.Line.Id)).ToList();
        if (shortages.Count > 0) throw AppException.InsufficientStock(shortages);
        foreach (var (line, change) in changes)
        {
            var product = store.Product(line.ProductId)!;
            var balance = store.Balance(a.Warehouse, line.ProductId);
            var cost = product.AverageCost is null || a.Reason == AdjustmentReason.OpeningStock ? line.UnitCost ?? 0 : product.AverageCost.Value;
            if (change > 0 && (product.AverageCost is null || a.Reason == AdjustmentReason.OpeningStock))
            {
                var totalQty = store.Balances.Where(kv => kv.Key.ProductId == product.Id).Sum(kv => kv.Value.OnHand);
                var oldValue = totalQty * (product.AverageCost ?? 0);
                product.AverageCost = totalQty + change == 0 ? cost : Math.Round((oldValue + change * cost) / (totalQty + change), 4);
            }
            balance.OnHand += change;
            balance.HasTransactions = true;
            line.PostedQuantityChange = change;
            line.UnitCost = cost;
        }
        a.PostedAt = now;
    }

    private InsufficientStockLine Shortage(string warehouse, int productId, decimal requested, int lineId)
    {
        var wh = store.Warehouse(warehouse);
        return new InsufficientStockLine(productId, store.Product(productId)!.Sku, wh.Id, wh.Name, store.Available(warehouse, productId), requested, lineId);
    }

    private sealed record Evaluation(decimal? Change, decimal? Cost, bool CostRequired, decimal? Value);

    private static Evaluation Evaluate(MockProduct p, AdjustmentReason reason, AdjustmentLineMode mode, decimal? counted, decimal? change, decimal? unitCost, decimal onHandBase)
    {
        decimal? resulting = mode == AdjustmentLineMode.Counted
            ? counted is { } c ? c - onHandBase : null
            : change;
        var costRequired = p.AverageCost is null || reason == AdjustmentReason.OpeningStock;
        var cost = costRequired ? unitCost : p.AverageCost;
        decimal? value = resulting is { } r && cost is { } k ? Math.Round(r * k, 2, MidpointRounding.AwayFromZero) : null;
        return new Evaluation(resulting, cost, costRequired, value);
    }

    private static (decimal Increase, decimal Decrease) Sum(IEnumerable<(decimal? Change, decimal? Value)> lines)
    {
        decimal inc = 0, dec = 0;
        foreach (var (change, value) in lines)
        {
            if (value is not { } v || change is not { } c) continue;
            if (c > 0) inc += v; else dec += v;
        }
        return (inc, dec);
    }

    /// <summary>BR-ADJ-03 and BR-ADJ-06, with the sentence the form and detail show.</summary>
    private static (bool Requires, string Hint) Approval(AdjustmentReason reason, IReadOnlyList<(decimal? Change, decimal? Value)> lines, decimal increaseValue, decimal threshold)
    {
        if (reason == AdjustmentReason.OpeningStock)
            return (false, "No approval needed. Opening stock posts as soon as it is submitted.");
        if (lines.Any(l => l.Change < 0))
            return (true, "This adjustment needs approval because it decreases stock, so an Inventory Manager must approve it before it posts. Quantities are checked again at posting.");
        if (increaseValue > threshold)
            return (true, $"This adjustment needs approval because its increase value ({Fmt.Money(increaseValue)}) is above the approval threshold of {Fmt.Money(threshold)}, so an Inventory Manager must approve it before it posts.");
        return (false, "No approval needed. Submitting posts this adjustment immediately.");
    }

    private (decimal Increase, decimal Decrease, decimal Net, bool Requires, string? Hint) Totals(MockAdjustment a, decimal threshold)
    {
        var evaluated = a.Lines.Select(l => LineChangeAndValue(a, l)).ToList();
        var (inc, dec) = Sum(evaluated);
        if (a.Status is not (AdjustmentStatus.Draft or AdjustmentStatus.Submitted)) return (inc, dec, inc + dec, false, null);
        var (requires, hint) = Approval(a.Reason, evaluated, inc, threshold);
        return (inc, dec, inc + dec, requires, hint);
    }

    private (decimal? Change, decimal? Value) LineChangeAndValue(MockAdjustment a, MockAdjustmentLine l)
    {
        var p = store.Product(l.ProductId)!;
        if (l.PostedQuantityChange is { } posted)
            return (posted, Math.Round(posted * (l.UnitCost ?? p.AverageCost ?? 0), 2, MidpointRounding.AwayFromZero));
        var e = Evaluate(p, a.Reason, l.Mode, l.CountedQuantity, l.QuantityChange, l.UnitCost, l.OnHandAtSubmit ?? store.OnHand(a.Warehouse, l.ProductId));
        return (e.Change, e.Value);
    }

    // ---------------------------------------------------------------- validation

    private MockWarehouse Validate(AdjustmentSaveRequest request)
    {
        var errors = new List<FieldError>();
        void Add(string field, string detail) => errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, detail));

        RequireOpeningStockPermission(request.Reason);
        MockWarehouse? wh = null;
        if (request.WarehouseId == 0) Add("warehouseId", "Choose a warehouse.");
        else wh = WarehouseInScope(request.WarehouseId);
        if (!Enum.IsDefined(request.Reason)) Add("reason", "Choose a reason.");
        if (request.Reason == AdjustmentReason.Other && string.IsNullOrWhiteSpace(request.Notes)) Add("notes", "A note is required for reason Other.");
        if (request.Notes?.Length > 1000) Add("notes", "At most 1000 characters.");
        if (request.Lines.Count == 0) Add("lines", "Add at least one line.");

        var seen = new HashSet<int>();
        for (var i = 0; i < request.Lines.Count; i++)
        {
            var l = request.Lines[i];
            var p = store.Product(l.ProductId);
            if (p is null) { Add($"lines[{i}].productId", "Choose a product."); continue; }
            if (!seen.Add(p.Id)) Add($"lines[{i}].productId", $"{p.Sku} is already on this adjustment.");
            if (l.Mode == AdjustmentLineMode.Counted)
            {
                if (l.CountedQuantity is not { } c) Add($"lines[{i}].countedQuantity", "Enter the counted quantity.");
                else if (c < 0) Add($"lines[{i}].countedQuantity", "Counted quantity can't be negative.");
                else QuantityFormat(i, "countedQuantity", c, p, Add);
            }
            else
            {
                if (l.QuantityChange is not { } c || c == 0) Add($"lines[{i}].quantityChange", "Enter a change other than 0.");
                else QuantityFormat(i, "quantityChange", c, p, Add);
            }
            var costRequired = p.AverageCost is null || request.Reason == AdjustmentReason.OpeningStock;
            if (costRequired && l.UnitCost is null) Add($"lines[{i}].unitCost", "Enter a unit cost: this product has no average cost yet.");
            if (l.UnitCost is < 0) Add($"lines[{i}].unitCost", "No negative amounts.");
            if (request.Reason == AdjustmentReason.OpeningStock && wh is not null)
            {
                if (store.Balances.TryGetValue((wh.Code, p.Id), out var b) && b.HasTransactions)
                    Add($"lines[{i}].productId", $"{p.Sku} already has transactions at {wh.Name}; opening stock is not allowed.");
                var change = l.Mode == AdjustmentLineMode.Counted ? l.CountedQuantity - store.OnHand(wh.Code, p.Id) : l.QuantityChange;
                if (change is <= 0) Add($"lines[{i}].{(l.Mode == AdjustmentLineMode.Counted ? "countedQuantity" : "quantityChange")}", "Opening stock can only increase stock.");
            }
        }
        if (errors.Count > 0) throw AppException.Validation(errors);
        return wh!;
    }

    private static void QuantityFormat(int i, string field, decimal value, MockProduct p, Action<string, string> add)
    {
        if (decimal.Round(value, 4) != value) add($"lines[{i}].{field}", "At most 4 decimals.");
        else if (!p.AllowsDecimal && decimal.Truncate(value) != value) add($"lines[{i}].{field}", $"Whole numbers only for {p.Unit}.");
    }

    private List<MockAdjustmentLine> BuildLines(AdjustmentSaveRequest request) => request.Lines.Select(l =>
    {
        var p = store.Product(l.ProductId)!;
        var costRequired = p.AverageCost is null || request.Reason == AdjustmentReason.OpeningStock;
        return new MockAdjustmentLine
        {
            Id = store.NextLineId(), ProductId = l.ProductId, Mode = l.Mode,
            CountedQuantity = l.Mode == AdjustmentLineMode.Counted ? l.CountedQuantity : null,
            QuantityChange = l.Mode == AdjustmentLineMode.Change ? l.QuantityChange : null,
            UnitCost = costRequired ? l.UnitCost : null,
        };
    }).ToList();

    // ---------------------------------------------------------------- mapping

    private AdjustmentDto ToDto(MockAdjustment a)
    {
        var wh = store.Warehouse(a.Warehouse);
        var showStock = user.HasPermission(Permissions.InventoryView);
        var lines = a.Lines.Select(l =>
        {
            var p = store.Product(l.ProductId)!;
            var current = store.OnHand(a.Warehouse, l.ProductId);
            var (change, value) = LineChangeAndValue(a, l);
            return new AdjustmentLineDto
            {
                StockAdjustmentItemId = l.Id, ProductId = p.Id, Sku = p.Sku, ProductName = p.Name, UnitCode = p.Unit, AllowsDecimal = p.AllowsDecimal,
                Mode = l.Mode, CountedQuantity = l.CountedQuantity, QuantityChange = l.QuantityChange, OnHandAtSubmit = l.OnHandAtSubmit,
                CurrentOnHand = showStock ? current : null,
                OnHandMoved = a.Status == AdjustmentStatus.Submitted && l.OnHandAtSubmit is { } s && s != current,
                PostedQuantityChange = l.PostedQuantityChange, ResultingChange = change ?? 0, AverageCost = p.AverageCost,
                UnitCost = l.UnitCost, UnitCostRequired = l.PostedQuantityChange is null && (p.AverageCost is null || a.Reason == AdjustmentReason.OpeningStock),
                Value = value ?? 0,
            };
        }).ToList();
        var totals = Totals(a, Threshold());
        return new AdjustmentDto
        {
            StockAdjustmentId = a.Id, AdjustmentNumber = a.Number, Warehouse = new WarehouseRefDto(wh.Id, wh.Code, wh.Name), Reason = a.Reason,
            Notes = a.Notes, Status = a.Status, CreatedAt = a.CreatedAt, CreatedByName = a.CreatedBy.Name, SubmittedAt = a.SubmittedAt,
            SubmittedByName = a.SubmittedBy?.Name, ApprovedAt = a.ApprovedAt, ApprovedByName = a.ApprovedBy?.Name, PostedAt = a.PostedAt,
            RejectedReason = a.Status == AdjustmentStatus.Draft ? a.RejectedReason : null,
            RejectedByName = a.Status == AdjustmentStatus.Draft ? a.RejectedBy?.Name : null,
            RejectedAt = a.Status == AdjustmentStatus.Draft ? a.RejectedAt : null,
            CancelledAt = a.CancelledAt, CancelledByName = a.CancelledBy?.Name, ReversedAt = a.ReversedAt, ReversedByName = a.ReversedBy?.Name,
            ReverseReason = a.ReverseReason, Lines = lines, IncreaseValue = totals.Increase, DecreaseValue = totals.Decrease, NetValue = totals.Net,
            RequiresApproval = totals.Requires, ApprovalReason = totals.Hint, OnHandHasMoved = lines.Any(l => l.OnHandMoved),
            AllowedActions = Actions(a), RowVersion = a.RowVersion,
        };
    }

    private IReadOnlyList<string> Actions(MockAdjustment a)
    {
        var openingOk = a.Reason != AdjustmentReason.OpeningStock || user.HasPermission(Permissions.InventoryOpeningStock);
        return AllowedActions.For(Flow, a.Status, user, InScope(a.Warehouse))
            .Add(DocumentActions.Edit, Permissions.AdjustmentsCreate, () => openingOk)
            .Add(DocumentActions.Submit, Permissions.AdjustmentsCreate, () => openingOk)
            .Add(DocumentActions.Approve, Permissions.AdjustmentsApprove, () => !IsCreatorOrSubmitter(a))
            .Add(DocumentActions.Reject, Permissions.AdjustmentsApprove, () => !IsCreatorOrSubmitter(a))
            .Add(DocumentActions.Reverse, Permissions.ReversalsPost)
            .Add(DocumentActions.Cancel, Permissions.AdjustmentsCreate)
            .Add(DocumentActions.Delete, Permissions.AdjustmentsCreate, () => IsMe(a.CreatedBy) && a.SubmittedAt is null)
            .Build();
    }

    // ---------------------------------------------------------------- helpers

    private MockAdjustment Find(int id)
    {
        var a = store.Adjustments.FirstOrDefault(x => x.Id == id) ?? throw AppException.NotFound();
        if (!InScope(a.Warehouse)) throw AppException.NotFound();
        return a;
    }

    private bool InScope(string warehouseCode) => user.CanAccessWarehouse(store.Warehouse(warehouseCode).Id);

    private MockWarehouse WarehouseInScope(int warehouseId)
    {
        var wh = store.WarehouseById(warehouseId) ?? throw AppException.Validation("warehouseId", "Choose an active warehouse.");
        if (!user.CanAccessWarehouse(wh.Id)) throw AppException.NotFound();
        return wh;
    }

    private void Require(string permission)
    {
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        if (!user.HasPermission(permission)) throw AppException.Forbidden(permission);
    }

    private void RequireOpeningStockPermission(AdjustmentReason reason)
    {
        if (reason == AdjustmentReason.OpeningStock && !user.HasPermission(Permissions.InventoryOpeningStock))
            throw AppException.Forbidden(Permissions.InventoryOpeningStock);
    }

    private static string RequireReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw AppException.Validation("reason", "A reason is required.");
        if (reason.Length > 500) throw AppException.Validation("reason", "At most 500 characters.");
        return reason.Trim();
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private MockUser Me() => new(user.UserName ?? "", user.FullName ?? user.UserName ?? "");

    private bool IsMe(MockUser? u) => u is not null && string.Equals(u.Email, user.UserName, StringComparison.OrdinalIgnoreCase);

    private bool IsCreatorOrSubmitter(MockAdjustment a) => IsMe(a.CreatedBy) || IsMe(a.SubmittedBy);

    private static decimal Threshold() => 1000m;

    private async Task<string> Currency(CancellationToken ct)
    {
        try { return (await settings.GetAsync(ct)).CurrencyCode; }
        catch (Exception) { return "USD"; }
    }
}
