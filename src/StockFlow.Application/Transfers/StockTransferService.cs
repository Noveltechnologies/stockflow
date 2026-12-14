using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Documents;
using StockFlow.Application.Idempotency;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Application.Lookups;
using StockFlow.Application.Numbering;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Application.Transfers.Contracts;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Workflows;
using static StockFlow.Application.Adjustments.StockDocHelpers;

namespace StockFlow.Application.Transfers;

/// <summary>
/// Stock transfers between warehouses (M4: S-26..S-28, BR-TRF-01..08). Dispatch posts Transfer Out and receipt posts
/// Transfer In through <see cref="IPostingService"/> inside <see cref="IPostingUnitOfWork.RunAsync{T}"/>. A transfer
/// is visible when its source or destination is in scope; acting needs the scope the action names (source for
/// edit/submit/dispatch/cancel, destination for receive). Contract: docs/architecture/stockdocs-contracts.md.
/// </summary>
public sealed class StockTransferService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IDocumentNumberService numbers,
    IBusinessClock clock,
    ISettingsService settings,
    IPostingService posting,
    IPostingUnitOfWork unitOfWork,
    IPdfDocumentRenderer pdf) : IStockTransferService
{
    public const string EntityType = "StockTransfer";
    private static Workflow<TransferStatus> Flow => TransferWorkflow.Instance;

    private static readonly Dictionary<string, string> SortAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["number"] = nameof(TransferListItemDto.TransferNumber), ["source"] = nameof(TransferListItemDto.SourceWarehouseName),
        ["destination"] = nameof(TransferListItemDto.DestinationWarehouseName), ["requestedBy"] = nameof(TransferListItemDto.RequestedByName),
    };

    // ------------------------------------------------------------------ queries

    public async Task<PagedResult<TransferListItemDto>> ListAsync(TransferFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        filter ??= new TransferFilter();
        page = page with { Sort = MapSort(page.Sort, SortAliases) };
        var me = user.UserId ?? Guid.Empty;
        var q = db.StockTransfers.AsNoTracking().InScopeAny(user, t => t.SourceWarehouseId, t => t.DestinationWarehouseId);
        var all = user.HasAllWarehouses;
        var scope = user.WarehouseIds.ToList();
        q = filter.Tab switch
        {
            TransferListTab.AwaitingApproval => user.HasPermission(Permissions.TransfersApprove)
                ? q.Where(t => t.Status == TransferStatus.Submitted && t.CreatedBy != me && t.SubmittedBy != me)
                : q.Where(_ => false),
            TransferListTab.ToDispatch => user.HasPermission(Permissions.TransfersDispatch)
                ? q.Where(t => t.Status == TransferStatus.Approved && (all || scope.Contains(t.SourceWarehouseId)))
                : q.Where(_ => false),
            TransferListTab.InTransit => user.HasPermission(Permissions.TransfersReceive)
                ? q.Where(t => t.Status == TransferStatus.InTransit && (all || scope.Contains(t.DestinationWarehouseId)))
                : q.Where(_ => false),
            TransferListTab.VarianceReview => q.Where(t => t.Status == TransferStatus.VarianceReview),
            _ => q,
        };
        if (filter.SourceWarehouseId is { } src) q = q.Where(t => t.SourceWarehouseId == src);
        if (filter.DestinationWarehouseId is { } dst) q = q.Where(t => t.DestinationWarehouseId == dst);
        if (filter.Status is { } status) q = q.Where(t => t.Status == status);
        if (filter.From is { } from)
        {
            var start = clock.StartOfBusinessDayUtc(from);
            q = q.Where(t => t.CreatedAt >= start);
        }
        if (filter.To is { } to)
        {
            var end = clock.StartOfBusinessDayUtc(to.AddDays(1));
            q = q.Where(t => t.CreatedAt < end);
        }
        if (page.SearchTerm is { } term)
            q = q.Where(t => t.TransferNumber.Contains(term) || (t.Notes != null && t.Notes.Contains(term))
                             || t.Items.Any(i => i.Product!.Sku.Contains(term)));

        var result = await q.Select(t => new TransferRow
        {
            StockTransferId = t.StockTransferId,
            TransferNumber = t.TransferNumber,
            CreatedAt = t.CreatedAt,
            SourceWarehouseId = t.SourceWarehouseId,
            SourceWarehouseName = t.SourceWarehouse!.Name,
            DestinationWarehouseId = t.DestinationWarehouseId,
            DestinationWarehouseName = t.DestinationWarehouse!.Name,
            LineCount = t.Items.Count,
            Status = t.Status,
            RequestedByName = db.Users.Where(u => u.Id == t.CreatedBy).Select(u => u.FullName).FirstOrDefault() ?? "",
        }).ToPagedResultAsync(page, "-createdAt,-stockTransferId", cancellationToken);

        return result.Map(r => new TransferListItemDto(r.StockTransferId, r.TransferNumber, r.CreatedAt, r.SourceWarehouseId, r.SourceWarehouseName,
            r.DestinationWarehouseId, r.DestinationWarehouseName, r.LineCount, r.Status, r.RequestedByName));
    }

    public async Task<TransferDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var transfer = await LoadAsync(id, tracked: false, cancellationToken);
        return await ToDtoAsync(transfer, cancellationToken);
    }

    public async Task<IReadOnlyList<WarehouseRefDto>> GetDestinationWarehousesAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersCreate);
        return await db.Warehouses.AsNoTracking().Where(w => w.IsActive).OrderBy(w => w.Name)
            .Select(w => new WarehouseRefDto(w.WarehouseId, w.Code, w.Name)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TransferProductOptionDto>> SearchProductsAsync(int sourceWarehouseId, string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersCreate);
        guard.RequireWarehouse(sourceWarehouseId);
        if (!await db.Warehouses.AnyAsync(w => w.WarehouseId == sourceWarehouseId, cancellationToken)) throw AppException.NotFound();
        var t = term?.Trim();
        var products = db.Products.AsNoTracking().Where(p => p.IsActive);
        if (!string.IsNullOrEmpty(t))
            products = products.Where(p => p.Sku.Contains(t) || p.Name.Contains(t) || (p.Barcode != null && p.Barcode == t));
        var rows = await products.OrderBy(p => p.Sku).Take(Math.Clamp(take, 1, 50))
            .Select(p => new
            {
                p.ProductId, p.Sku, p.Name, Unit = p.UnitOfMeasure!.Code, p.UnitOfMeasure.AllowsDecimal,
                Balance = db.InventoryBalances.Where(b => b.ProductId == p.ProductId && b.WarehouseId == sourceWarehouseId)
                    .Select(b => new { b.QuantityOnHand, b.QuantityReserved }).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new TransferProductOptionDto(r.ProductId, r.Sku, r.Name, r.Unit, r.AllowsDecimal,
            r.Balance?.QuantityOnHand ?? 0, (r.Balance?.QuantityOnHand ?? 0) - (r.Balance?.QuantityReserved ?? 0))).ToList();
    }

    // ------------------------------------------------------------------ drafts

    public async Task<TransferDto> CreateAsync(TransferSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersCreate);
        ArgumentNullException.ThrowIfNull(request);
        await ValidateAsync(request, cancellationToken);

        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var transfer = new StockTransfer
            {
                TransferNumber = await numbers.NextAsync(DocumentType.TRF, ct),
                SourceWarehouseId = request.SourceWarehouseId,
                DestinationWarehouseId = request.DestinationWarehouseId,
                Notes = Clean(request.Notes),
            };
            SyncItems(transfer, request);
            db.StockTransfers.Add(transfer);
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, transfer.StockTransferId.ToString(Culture),
                $"{transfer.TransferNumber} created ({transfer.Items.Count} line(s))",
                new { transfer.SourceWarehouseId, transfer.DestinationWarehouseId, Lines = transfer.Items.Count });
            await db.SaveChangesAsync(ct);
            return transfer.StockTransferId;
        }, cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task<TransferDto> UpdateAsync(int id, TransferSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersCreate);
        ArgumentNullException.ThrowIfNull(request);
        var transfer = await LoadAsync(id, tracked: true, cancellationToken);
        RequireSource(transfer);
        transfer.EnsureEditable();
        CheckVersion(db, transfer, request.RowVersion);
        await ValidateAsync(request, cancellationToken);

        transfer.SourceWarehouseId = request.SourceWarehouseId;
        transfer.DestinationWarehouseId = request.DestinationWarehouseId;
        transfer.Notes = Clean(request.Notes);
        SyncItems(transfer, request);
        db.Entry(transfer).State = EntityState.Modified;
        audit.WriteUpdate(transfer, EntityType, id.ToString(Culture), $"{transfer.TransferNumber} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersCreate);
        var transfer = await LoadAsync(id, tracked: true, cancellationToken);
        RequireSource(transfer);
        Flow.EnsureAllowed(transfer.Status, DocumentActions.Delete);
        if (transfer.CreatedBy != user.UserId || transfer.SubmittedAt is not null)
            throw new AppException(ErrorCodes.Forbidden, "Only the creator can delete a draft that was never submitted.");
        CheckVersion(db, transfer, rowVersion);
        db.StockTransfers.Remove(transfer);
        audit.Write(AuditActions.Delete, EntityType, id.ToString(Culture), $"{transfer.TransferNumber} deleted");
        await db.SaveChangesAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ workflow

    public async Task<TransferDto> SubmitAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersCreate);
        var transfer = await LoadAsync(id, tracked: true, cancellationToken);
        RequireSource(transfer);
        Flow.EnsureAllowed(transfer.Status, DocumentActions.Submit);
        CheckVersion(db, transfer, rowVersion);
        if (transfer.Items.Count == 0) throw AppException.Validation("lines", "Add at least one line.");
        transfer.Submit(user.RequireUserId(), clock.UtcNow);
        audit.Write(AuditActions.Submit, EntityType, id.ToString(Culture), $"{transfer.TransferNumber} submitted for approval");
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task<TransferDto> ApproveAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersApprove);
        var transfer = await LoadAsync(id, tracked: true, cancellationToken);
        Flow.EnsureAllowed(transfer.Status, DocumentActions.Approve);
        CheckVersion(db, transfer, rowVersion);
        transfer.Approve(user.RequireUserId(), clock.UtcNow); // BR-TRF-03: not the requester; no reservation
        audit.Write(AuditActions.Approve, EntityType, id.ToString(Culture), $"{transfer.TransferNumber} approved");
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task<TransferDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersApprove);
        var transfer = await LoadAsync(id, tracked: true, cancellationToken);
        Flow.EnsureAllowed(transfer.Status, DocumentActions.Reject);
        CheckVersion(db, transfer, rowVersion);
        transfer.Reject(user.RequireUserId(), clock.UtcNow, reason);
        audit.Write(AuditActions.Reject, EntityType, id.ToString(Culture), $"{transfer.TransferNumber} rejected: {transfer.RejectedReason}",
            new { reason = transfer.RejectedReason });
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public Task<TransferDto> DispatchAsync(int id, TransferDispatchRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersDispatch);
        ArgumentNullException.ThrowIfNull(request);
        return unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/stock-transfers/{id}/dispatch",
            IdempotencyService.ComputeHash(new { id, request.Lines, request.RowVersion }), async ct =>
        {
            var transfer = await LoadAsync(id, tracked: true, ct);
            RequireSource(transfer);
            Flow.EnsureAllowed(transfer.Status, DocumentActions.Dispatch);
            CheckVersion(db, transfer, request.RowVersion);

            var units = await UnitsAsync(transfer.Items.Select(i => i.ProductId), ct);
            var input = (request.Lines ?? []).Where(l => l is not null).ToList();
            var v = new ValidationBuilder();
            foreach (var unknown in input.Where(l => transfer.Items.All(i => i.StockTransferItemId != l.StockTransferItemId)))
                v.Add($"lines[{unknown.StockTransferItemId}].quantityDispatched", "This line is not on the transfer.");
            var quantities = new Dictionary<int, decimal>();
            foreach (var item in transfer.Items)
            {
                var qty = input.Where(l => l.StockTransferItemId == item.StockTransferItemId).Select(l => l.QuantityDispatched).FirstOrDefault();
                var field = $"lines[{item.StockTransferItemId}].quantityDispatched";
                v.Quantity(qty, field, units[item.ProductId].AllowsDecimal, allowZero: true);
                if (qty > item.QuantityRequested) v.Add(field, $"At most the requested {Qty(item.QuantityRequested)}.");
                quantities[item.StockTransferItemId] = qty;
            }
            if (!v.HasErrors && quantities.Values.All(q => q == 0)) v.Add("lines", "Dispatch at least one line.");
            v.ThrowIfAny();

            // BR-TRF-04: each line ≤ available at the source, read under lock (the engine re-checks in the same statement).
            var balances = await posting.LockBalancesAsync(transfer.Items.Select(i => new StockKey(i.ProductId, transfer.SourceWarehouseId)), ct);
            var sourceName = await db.Warehouses.Where(w => w.WarehouseId == transfer.SourceWarehouseId).Select(w => w.Name).FirstAsync(ct);
            var shortages = transfer.Items
                .Where(i => quantities[i.StockTransferItemId] > balances[new StockKey(i.ProductId, transfer.SourceWarehouseId)].Available)
                .Select(i => new InsufficientStockLine(i.ProductId, units[i.ProductId].Sku, transfer.SourceWarehouseId, sourceName,
                    Math.Max(0, balances[new StockKey(i.ProductId, transfer.SourceWarehouseId)].Available), quantities[i.StockTransferItemId], i.StockTransferItemId))
                .ToList();
            if (shortages.Count > 0) throw AppException.InsufficientStock(shortages);

            foreach (var item in transfer.Items) item.QuantityDispatched = quantities[item.StockTransferItemId]; // remainder dropped
            transfer.MarkDispatched(user.RequireUserId(), clock.UtcNow);
            audit.Write(AuditActions.Dispatch, EntityType, id.ToString(Culture), $"{transfer.TransferNumber} dispatched",
                new { Lines = transfer.Items.Select(i => new { i.StockTransferItemId, i.QuantityRequested, i.QuantityDispatched }).ToList() });

            var result = await posting.PostAsync(new PostingRequest
            {
                SourceType = PostingSourceType.TransferDispatch,
                SourceId = transfer.StockTransferId,
                IdempotencyKey = idempotencyKey,
                DocumentNumber = transfer.TransferNumber,
                Lines = transfer.Items.Where(i => i.QuantityDispatched > 0).Select(i => new PostingLine
                {
                    SourceLineId = i.StockTransferItemId, ProductId = i.ProductId, WarehouseId = transfer.SourceWarehouseId,
                    TransactionType = TransactionType.TransferOut, Quantity = -i.QuantityDispatched, // at current average (BR-COST-02)
                }).ToList(),
            }, ct);
            foreach (var item in transfer.Items.Where(i => i.QuantityDispatched > 0))
                item.UnitCost = result.LineFor(item.StockTransferItemId).UnitCost;
            await db.SaveChangesAsync(ct);
            return await ToDtoAsync(transfer, ct);
        }, cancellationToken);
    }

    public Task<TransferDto> ReceiveAsync(int id, TransferReceiveRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersReceive);
        ArgumentNullException.ThrowIfNull(request);
        return unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/stock-transfers/{id}/receive",
            IdempotencyService.ComputeHash(new { id, request.Lines, request.RowVersion }), async ct =>
        {
            var transfer = await LoadAsync(id, tracked: true, ct);
            if (!user.CanAccessWarehouse(transfer.DestinationWarehouseId)) throw AppException.NotFound(); // BR-TRF-05
            Flow.EnsureAllowed(transfer.Status, DocumentActions.Receive);
            CheckVersion(db, transfer, request.RowVersion);

            var units = await UnitsAsync(transfer.Items.Select(i => i.ProductId), ct);
            var input = (request.Lines ?? []).Where(l => l is not null).ToList();
            var v = new ValidationBuilder();
            foreach (var unknown in input.Where(l => transfer.Items.All(i => i.StockTransferItemId != l.StockTransferItemId)))
                v.Add($"lines[{unknown.StockTransferItemId}].quantityReceived", "This line is not on the transfer.");
            var received = new Dictionary<int, (decimal Quantity, string? Reason)>();
            foreach (var item in transfer.Items)
            {
                var line = input.FirstOrDefault(l => l.StockTransferItemId == item.StockTransferItemId);
                var qty = line?.QuantityReceived ?? 0;
                var field = $"lines[{item.StockTransferItemId}].quantityReceived";
                v.Quantity(qty, field, units[item.ProductId].AllowsDecimal, allowZero: true);
                if (qty > item.QuantityDispatched) v.Add(field, $"At most the dispatched {Qty(item.QuantityDispatched)}.");
                var reason = Clean(line?.VarianceReason);
                var reasonField = $"lines[{item.StockTransferItemId}].varianceReason";
                if (qty < item.QuantityDispatched && reason is null) v.Add(reasonField, "A reason is required for the shortfall."); // BR-TRF-06
                if (reason?.Length > 500) v.Add(reasonField, "The reason can be at most 500 characters.");
                received[item.StockTransferItemId] = (qty, qty < item.QuantityDispatched ? reason : null);
            }
            v.ThrowIfAny();

            foreach (var item in transfer.Items)
            {
                (item.QuantityReceived, item.VarianceReason) = received[item.StockTransferItemId];
            }
            transfer.MarkReceived(user.RequireUserId(), clock.UtcNow);
            audit.Write(AuditActions.Receive, EntityType, id.ToString(Culture),
                transfer.Status == TransferStatus.VarianceReview ? $"{transfer.TransferNumber} received short (variance review)" : $"{transfer.TransferNumber} received",
                new { transfer.Status, Lines = transfer.Items.Select(i => new { i.StockTransferItemId, i.QuantityDispatched, i.QuantityReceived, i.VarianceReason }).ToList() });

            var lines = transfer.Items.Where(i => i.QuantityReceived > 0).ToList();
            if (lines.Count > 0)
            {
                // BR-TRF-05: Transfer In at the dispatch unit cost.
                var dispatch = await posting.FindPostingAsync(PostingSourceType.TransferDispatch, transfer.StockTransferId, cancellationToken: ct);
                await posting.PostAsync(new PostingRequest
                {
                    SourceType = PostingSourceType.TransferReceipt,
                    SourceId = transfer.StockTransferId,
                    IdempotencyKey = idempotencyKey,
                    DocumentNumber = transfer.TransferNumber,
                    Lines = lines.Select(i => new PostingLine
                    {
                        SourceLineId = i.StockTransferItemId, ProductId = i.ProductId, WarehouseId = transfer.DestinationWarehouseId,
                        TransactionType = TransactionType.TransferIn, Quantity = i.QuantityReceived,
                        UnitCost = dispatch?.Lines.FirstOrDefault(l => l.SourceLineId == i.StockTransferItemId)?.UnitCost ?? i.UnitCost ?? 0,
                    }).ToList(),
                }, ct);
            }
            await db.SaveChangesAsync(ct);
            return await ToDtoAsync(transfer, ct);
        }, cancellationToken);
    }

    public async Task<TransferDto> AcknowledgeVarianceAsync(int id, string? comment, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersApprove);
        var transfer = await LoadAsync(id, tracked: true, cancellationToken);
        Flow.EnsureAllowed(transfer.Status, DocumentActions.AcknowledgeVariance);
        CheckVersion(db, transfer, rowVersion);
        var note = OptionalReason(comment, "comment");
        transfer.AcknowledgeVariance(user.RequireUserId(), clock.UtcNow); // BR-TRF-07: not the receiver
        audit.Write(AuditActions.AcknowledgeVariance, EntityType, id.ToString(Culture),
            note is null ? $"{transfer.TransferNumber} variance acknowledged" : $"{transfer.TransferNumber} variance acknowledged: {note}",
            new { comment = note, Variance = transfer.Items.Where(i => i.Variance > 0).Select(i => new { i.StockTransferItemId, i.Variance, i.VarianceReason }).ToList() });
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task<TransferDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.TransfersCreate);
        var transfer = await LoadAsync(id, tracked: true, cancellationToken);
        RequireSource(transfer);
        Flow.EnsureAllowed(transfer.Status, DocumentActions.Cancel); // BR-TRF-08: only before dispatch
        CheckVersion(db, transfer, rowVersion);
        transfer.Cancel(user.RequireUserId(), clock.UtcNow, reason);
        audit.Write(AuditActions.Cancel, EntityType, id.ToString(Culture), $"{transfer.TransferNumber} cancelled: {transfer.CancelReason}",
            new { reason = transfer.CancelReason });
        await db.SaveChangesAsync(cancellationToken);
        return await LoadDtoAsync(id, cancellationToken);
    }

    public async Task<TransferNoteFile> GetTransferNotePdfAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var t = await LoadAsync(id, tracked: false, cancellationToken);
        if (!CanPrint(t.Status)) throw DomainException.InvalidTransition(Flow.DocumentType, TransferActions.Print, EnumDisplay.Label(t.Status));

        var warehouses = await db.Warehouses.AsNoTracking()
            .Where(w => w.WarehouseId == t.SourceWarehouseId || w.WarehouseId == t.DestinationWarehouseId)
            .ToDictionaryAsync(w => w.WarehouseId, cancellationToken);
        var units = await UnitsAsync(t.Items.Select(i => i.ProductId), cancellationToken);
        var names = await UserNamesAsync(db, [t.CreatedBy, t.ApprovedBy, t.DispatchedBy, t.ReceivedBy], cancellationToken);
        var company = (await settings.GetAsync(cancellationToken)).CompanyName;
        var received = t.ReceivedAt is not null;

        PdfParty Party(string heading, int warehouseId)
        {
            var w = warehouses[warehouseId];
            var lines = new List<string> { $"{w.Name} ({w.Code})" };
            lines.AddRange(PdfFormat.Address(w.AddressLine1, w.AddressLine2, w.City, w.Region, w.PostalCode, w.Country));
            return new PdfParty(heading, lines);
        }

        static string Who(string? name, string? when) => name is null ? "-" : when is null ? name : $"{name}, {when}";

        var dispatched = t.DispatchedAt is not null;
        var rows = t.Items.OrderBy(i => i.StockTransferItemId).Select((i, n) => (IReadOnlyList<string>)
        [
            (n + 1).ToString(Culture), units[i.ProductId].Sku, units[i.ProductId].Name, units[i.ProductId].Code,
            PdfFormat.Qty(i.QuantityRequested), dispatched ? PdfFormat.Qty(i.QuantityDispatched) : "", received ? PdfFormat.Qty(i.QuantityReceived) : "",
        ]).ToList();

        var bytes = pdf.Render(new PdfDocumentModel
        {
            CompanyName = company,
            Title = "Transfer note",
            Number = t.TransferNumber,
            Status = EnumDisplay.Label(t.Status),
            Facts =
            [
                new("Requested by", Who(names.Name(t.CreatedBy), Date(t.CreatedAt))),
                new("Approved by", Who(names.Name(t.ApprovedBy), Date(t.ApprovedAt))),
                new("Dispatched by", Who(names.Name(t.DispatchedBy), Date(t.DispatchedAt))),
                new("Received by", Who(names.Name(t.ReceivedBy), Date(t.ReceivedAt))),
            ],
            Parties = [Party("From (source)", t.SourceWarehouseId), Party("To (destination)", t.DestinationWarehouseId)],
            Table = new PdfTable(
            [
                new("#", 0.4f, PdfAlign.Right), new("SKU", 1.3f), new("Product", 3), new("Unit", 0.7f),
                new("Requested", 1, PdfAlign.Right), new("Dispatched", 1, PdfAlign.Right), new("Received", 1, PdfAlign.Right),
            ], rows),
            Notes = t.Notes,
            SignatureBoxes = ["Dispatched by", "Received by"],
            Footer = $"Generated {PdfFormat.DateTime(clock.ToBusinessTime(clock.UtcNow))} by {user.FullName ?? user.UserName}",
        });
        return new TransferNoteFile($"{t.TransferNumber}.pdf", "application/pdf", bytes);
    }

    // ------------------------------------------------------------------ helpers

    private string? Date(DateTime? utc) =>
        utc is { } v ? clock.ToBusinessTime(v).ToString("d MMM yyyy HH:mm", Culture) : null;

    private static bool CanPrint(TransferStatus status) =>
        status is TransferStatus.Approved or TransferStatus.InTransit or TransferStatus.VarianceReview or TransferStatus.Received;

    /// <summary>BR-TRF-01/02 for a create/update body.</summary>
    private async Task ValidateAsync(TransferSaveRequest request, CancellationToken ct)
    {
        var v = new ValidationBuilder();
        var lines = request.Lines ?? [];
        if (request.SourceWarehouseId <= 0) v.Add("sourceWarehouseId", "Choose the source warehouse.");
        else
        {
            guard.RequireWarehouse(request.SourceWarehouseId); // requester needs the source in scope (404 otherwise)
            var source = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == request.SourceWarehouseId)
                .Select(w => new { w.Name, w.IsActive }).FirstOrDefaultAsync(ct);
            if (source is null) v.Add("sourceWarehouseId", "Choose an active warehouse.");
            else if (!source.IsActive) throw AppException.InactiveReference(source.Name, "sourceWarehouseId");
        }
        if (request.DestinationWarehouseId <= 0) v.Add("destinationWarehouseId", "Choose the destination warehouse.");
        else
        {
            var destination = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == request.DestinationWarehouseId)
                .Select(w => new { w.Name, w.IsActive }).FirstOrDefaultAsync(ct);
            if (destination is null) v.Add("destinationWarehouseId", "Choose an active warehouse.");
            else if (!destination.IsActive) throw AppException.InactiveReference(destination.Name, "destinationWarehouseId");
        }
        if (request.SourceWarehouseId > 0 && request.SourceWarehouseId == request.DestinationWarehouseId)
            v.Add("destinationWarehouseId", "Destination must differ from the source warehouse.");
        v.MaxLength(request.Notes, "notes", "Notes", 1000);
        if (lines.Count == 0) v.Add("lines", "Add at least one line.");

        var ids = lines.Where(l => l is not null && l.ProductId > 0).Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.ProductId))
            .Select(p => new { p.ProductId, p.Sku, p.Name, p.IsActive, p.UnitOfMeasure!.AllowsDecimal })
            .ToDictionaryAsync(p => p.ProductId, ct);
        var seen = new HashSet<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l is null || !products.TryGetValue(l.ProductId, out var p)) { v.Add($"lines[{i}].productId", "Choose a product."); continue; }
            if (!p.IsActive) throw AppException.InactiveReference($"{p.Sku} {p.Name}", $"lines[{i}].productId");
            if (!seen.Add(p.ProductId)) v.Add($"lines[{i}].productId", $"{p.Sku} is already on this transfer.");
            v.Quantity(l.QuantityRequested, $"lines[{i}].quantityRequested", p.AllowsDecimal);
        }
        v.ThrowIfAny();
    }

    private static void SyncItems(StockTransfer transfer, TransferSaveRequest request)
    {
        var wanted = request.Lines.ToDictionary(l => l.ProductId);
        transfer.Items.RemoveAll(i => !wanted.ContainsKey(i.ProductId));
        foreach (var l in request.Lines)
        {
            var item = transfer.Items.FirstOrDefault(i => i.ProductId == l.ProductId);
            if (item is null)
            {
                item = new StockTransferItem { ProductId = l.ProductId };
                transfer.Items.Add(item);
            }
            item.QuantityRequested = l.QuantityRequested;
        }
    }

    /// <summary>Loads a transfer visible to the user (source or destination in scope), else 404.</summary>
    private async Task<StockTransfer> LoadAsync(int id, bool tracked, CancellationToken ct)
    {
        var query = tracked ? db.StockTransfers : db.StockTransfers.AsNoTracking();
        var transfer = await query.Include(t => t.Items).Where(t => t.StockTransferId == id).FirstOrNotFoundAsync(ct);
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        if (!user.CanAccessWarehouse(transfer.SourceWarehouseId) && !user.CanAccessWarehouse(transfer.DestinationWarehouseId))
            throw AppException.NotFound();
        return transfer;
    }

    /// <summary>Requester-side actions need the source in scope (404 otherwise).</summary>
    private void RequireSource(StockTransfer transfer)
    {
        if (!user.CanAccessWarehouse(transfer.SourceWarehouseId)) throw AppException.NotFound();
    }

    private sealed record UnitInfo(string Sku, string Name, string Code, bool AllowsDecimal);

    private async Task<Dictionary<int, UnitInfo>> UnitsAsync(IEnumerable<int> productIds, CancellationToken ct)
    {
        var list = productIds.Distinct().ToList();
        return await db.Products.AsNoTracking().Where(p => list.Contains(p.ProductId))
            .Select(p => new { p.ProductId, Info = new UnitInfo(p.Sku, p.Name, p.UnitOfMeasure!.Code, p.UnitOfMeasure.AllowsDecimal) })
            .ToDictionaryAsync(p => p.ProductId, p => p.Info, ct);
    }

    private async Task<TransferDto> LoadDtoAsync(int id, CancellationToken ct) =>
        await ToDtoAsync(await LoadAsync(id, tracked: false, ct), ct);

    private async Task<TransferDto> ToDtoAsync(StockTransfer t, CancellationToken ct)
    {
        var warehouses = await db.Warehouses.AsNoTracking()
            .Where(w => w.WarehouseId == t.SourceWarehouseId || w.WarehouseId == t.DestinationWarehouseId)
            .Select(w => new WarehouseRefDto(w.WarehouseId, w.Code, w.Name))
            .ToDictionaryAsync(w => w.WarehouseId, ct);
        var units = await UnitsAsync(t.Items.Select(i => i.ProductId), ct);
        var beforeDispatch = t.Status is TransferStatus.Draft or TransferStatus.Submitted or TransferStatus.Approved;
        var showSource = beforeDispatch && user.HasPermission(Permissions.InventoryView) && user.CanAccessWarehouse(t.SourceWarehouseId);
        var available = new Dictionary<int, decimal>();
        if (showSource)
        {
            var ids = units.Keys.ToList();
            available = await db.InventoryBalances.AsNoTracking()
                .Where(b => b.WarehouseId == t.SourceWarehouseId && ids.Contains(b.ProductId))
                .ToDictionaryAsync(b => b.ProductId, b => b.QuantityOnHand - b.QuantityReserved, ct);
        }
        var isDraft = t.Status == TransferStatus.Draft;
        var reject = isDraft && t.RejectedReason is not null ? await LatestRejectAsync(db, EntityType, t.StockTransferId, ct) : default;
        var names = await UserNamesAsync(db, [t.CreatedBy, t.SubmittedBy, t.ApprovedBy, t.DispatchedBy, t.ReceivedBy, t.VarianceAcknowledgedBy, t.CancelledBy, reject.UserId], ct);
        var dispatched = t.DispatchedAt is not null;
        var received = t.ReceivedAt is not null;

        var lines = t.Items.OrderBy(i => i.StockTransferItemId).Select(i =>
        {
            var u = units[i.ProductId];
            return new TransferLineDto
            {
                StockTransferItemId = i.StockTransferItemId,
                ProductId = i.ProductId,
                Sku = u.Sku,
                ProductName = u.Name,
                UnitCode = u.Code,
                AllowsDecimal = u.AllowsDecimal,
                QuantityRequested = i.QuantityRequested,
                QuantityDispatched = i.QuantityDispatched,
                QuantityReceived = i.QuantityReceived,
                QuantityDropped = dispatched ? i.QuantityRequested - i.QuantityDispatched : 0,
                Variance = received ? i.QuantityDispatched - i.QuantityReceived : 0,
                VarianceReason = i.VarianceReason,
                UnitCost = i.UnitCost,
                AvailableAtSource = showSource ? available.GetValueOrDefault(i.ProductId) : null,
            };
        }).ToList();

        return new TransferDto
        {
            StockTransferId = t.StockTransferId,
            TransferNumber = t.TransferNumber,
            Source = warehouses[t.SourceWarehouseId],
            Destination = warehouses[t.DestinationWarehouseId],
            Status = t.Status,
            Notes = t.Notes,
            CreatedAt = t.CreatedAt,
            RequestedByName = names.Name(t.CreatedBy) ?? "",
            SubmittedAt = t.SubmittedAt,
            SubmittedByName = names.Name(t.SubmittedBy),
            ApprovedAt = t.ApprovedAt,
            ApprovedByName = names.Name(t.ApprovedBy),
            DispatchedAt = t.DispatchedAt,
            DispatchedByName = names.Name(t.DispatchedBy),
            ReceivedAt = t.ReceivedAt,
            ReceivedByName = names.Name(t.ReceivedBy),
            VarianceAcknowledgedAt = t.VarianceAcknowledgedAt,
            VarianceAcknowledgedByName = names.Name(t.VarianceAcknowledgedBy),
            CancelledAt = t.CancelledAt,
            CancelledByName = names.Name(t.CancelledBy),
            CancelReason = t.CancelReason,
            RejectedReason = isDraft ? t.RejectedReason : null,
            RejectedByName = reject.UserId is not null ? names.Name(reject.UserId) : reject.UserName,
            RejectedAt = reject.At,
            Lines = lines,
            HasVariance = lines.Any(l => l.Variance > 0),
            AllowedActions = Actions(t),
            RowVersion = t.RowVersion,
        };
    }

    private IReadOnlyList<string> Actions(StockTransfer t)
    {
        var me = user.UserId;
        var source = user.CanAccessWarehouse(t.SourceWarehouseId);
        var destination = user.CanAccessWarehouse(t.DestinationWarehouseId);
        var requester = me is not null && (t.CreatedBy == me || t.SubmittedBy == me);
        return AllowedActions.For(Flow, t.Status, user, source || destination)
            .Add(DocumentActions.Edit, Permissions.TransfersCreate, inScopeOverride: source)
            .Add(DocumentActions.Delete, Permissions.TransfersCreate, () => me is not null && t.CreatedBy == me && t.SubmittedAt is null, inScopeOverride: source)
            .Add(DocumentActions.Submit, Permissions.TransfersCreate, inScopeOverride: source)
            .Add(DocumentActions.Approve, Permissions.TransfersApprove, () => !requester)
            .Add(DocumentActions.Reject, Permissions.TransfersApprove, () => !requester)
            .Add(DocumentActions.Dispatch, Permissions.TransfersDispatch, inScopeOverride: source)
            .Add(DocumentActions.Receive, Permissions.TransfersReceive, inScopeOverride: destination)
            .Add(DocumentActions.AcknowledgeVariance, Permissions.TransfersApprove, () => t.ReceivedBy != me)
            .Add(DocumentActions.Cancel, Permissions.TransfersCreate, inScopeOverride: source)
            .AddExtra(TransferActions.Print, Permissions.InventoryView, () => CanPrint(t.Status))
            .Build();
    }

    private sealed class TransferRow
    {
        public int StockTransferId { get; set; }
        public string TransferNumber { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public int SourceWarehouseId { get; set; }
        public string SourceWarehouseName { get; set; } = "";
        public int DestinationWarehouseId { get; set; }
        public string DestinationWarehouseName { get; set; } = "";
        public int LineCount { get; set; }
        public TransferStatus Status { get; set; }
        public string RequestedByName { get; set; } = "";
    }
}
