using AuthDemo.Data;
using AuthDemo.Helpers;
using AuthDemo.Models;
using AuthDemo.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Controllers;

[ApiController]
[Authorize(Roles = "Pharmacist")]
[Route("api/pharmacist/stock-transfers")]
public sealed class PharmacistStockTransfersController : PharmacyApiControllerBase
{
    private readonly AppDbContext _db;
    private readonly AdminNotificationService? _notifications;
    private readonly IPharmacyRealtimeNotifier? _realtime;

    public PharmacistStockTransfersController(
        AppDbContext db,
        AdminNotificationService? notifications = null,
        IPharmacyRealtimeNotifier? realtime = null)
    {
        _db = db;
        _notifications = notifications;
        _realtime = realtime;
    }

    private async Task<(bool Ok, int PharmacyId, int BranchId, string BranchName)> ResolvePharmacistScopeAsync(
        CancellationToken ct)
    {
        var pharmacist = await _db.Users.AsNoTracking()
            .Where(u =>
                u.Id == UserId &&
                u.Role == "Pharmacist" &&
                u.IsActive &&
                u.PharmacyId != null &&
                u.BranchId != null &&
                u.Branch != null &&
                u.Branch.PharmacyId == u.PharmacyId &&
                u.Branch.IsActive)
            .Select(u => new
            {
                PharmacyId = u.PharmacyId!.Value,
                BranchId = u.BranchId!.Value,
                BranchName = u.Branch!.Name
            })
            .FirstOrDefaultAsync(ct);

        return pharmacist == null
            ? (false, 0, 0, string.Empty)
            : (true, pharmacist.PharmacyId, pharmacist.BranchId, pharmacist.BranchName);
    }

    private static string? AsSafeDisplayString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? status = null,
        CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store, private";
        Response.Headers.Pragma = "no-cache";

        var scope = await ResolvePharmacistScopeAsync(ct);
        if (!scope.Ok)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { Success = false, Code = "PHARMACIST_BRANCH_REQUIRED", Message = "No active pharmacist assignment for this pharmacy branch." });

        try
        {
            var query = _db.StockTransfers.AsNoTracking()
                .Where(t => t.PharmacyId == scope.PharmacyId && t.ToBranchId == scope.BranchId);

            if (!string.IsNullOrWhiteSpace(status) &&
                !string.Equals(status.Trim(), "All", StringComparison.OrdinalIgnoreCase))
            {
                var normalizedStatus = status.Trim();
                query = query.Where(t => t.Status == normalizedStatus);
            }

            var rows = await query
                .OrderByDescending(t => t.RequestedAt)
                .ThenByDescending(t => t.Id)
                .ToListAsync(ct);

            var branchIds = rows.SelectMany(r => new[] { r.FromBranchId, r.ToBranchId }).Distinct().ToArray();
            var branchNames = branchIds.Length == 0
                ? new Dictionary<int, string>()
                : await _db.Branches.AsNoTracking()
                    .Where(b => b.PharmacyId == scope.PharmacyId && branchIds.Contains(b.Id))
                    .ToDictionaryAsync(b => b.Id, b => b.Name, ct);

            var publicBranchMap = branchIds.Length == 0
                ? new Dictionary<int, int>()
                : await _db.PharmacyBranchIdentities.AsNoTracking()
                    .Where(p => p.PharmacyId == scope.PharmacyId && branchIds.Contains(p.ExistingBranchId))
                    .ToDictionaryAsync(p => p.ExistingBranchId, p => p.BranchId, ct);

            var medIds = rows.Select(r => r.MedicineId).Distinct().ToArray();
            var medNames = medIds.Length == 0
                ? new Dictionary<int, string>()
                : await _db.Medicines.AsNoTracking()
                    .Where(m => medIds.Contains(m.Id))
                    .ToDictionaryAsync(m => m.Id, m => m.Name, ct);

            var batchIds = rows.Where(r => r.MedicineBatchId.HasValue).Select(r => r.MedicineBatchId!.Value).Distinct().ToArray();
            var batchNumbers = batchIds.Length == 0
                ? new Dictionary<int, string>()
                : await _db.MedicineBatches.AsNoTracking()
                    .Where(b => batchIds.Contains(b.Id))
                    .ToDictionaryAsync(b => b.Id, b => b.BatchNumber, ct);

            var items = rows.Select(t => new
            {
                t.Id,
                TransferId = t.Id,
                TransferNumber = $"ST-{t.Id}",
                Status = AsSafeDisplayString(t.Status),
                FromBranchId = publicBranchMap.TryGetValue(t.FromBranchId, out var pf) ? pf : t.FromBranchId,
                FromLocation = branchNames.TryGetValue(t.FromBranchId, out var fn) ? AsSafeDisplayString(fn) : null,
                ToBranchId = publicBranchMap.TryGetValue(t.ToBranchId, out var pt) ? pt : t.ToBranchId,
                ToLocation = branchNames.TryGetValue(t.ToBranchId, out var tn) ? AsSafeDisplayString(tn) : AsSafeDisplayString(scope.BranchName),
                t.MedicineId,
                MedicineName = medNames.TryGetValue(t.MedicineId, out var mn) ? AsSafeDisplayString(mn) : null,
                t.MedicineBatchId,
                BatchNumber = t.MedicineBatchId.HasValue && batchNumbers.TryGetValue(t.MedicineBatchId.Value, out var bn) ? AsSafeDisplayString(bn) : null,
                t.Quantity,
                RequestedBy = AsSafeDisplayString(t.RequestedBy),
                ApprovedBy = AsSafeDisplayString(t.ApprovedBy),
                t.RequestedAt,
                t.CompletedAt
            }).ToList();

            var publicScopeBranchId = await PharmacyPublicBranchMapper.GetPublicBranchIdAsync(
                _db, scope.PharmacyId, scope.BranchId, ct);

            return Ok(new
            {
                Success = true,
                PharmacyId = scope.PharmacyId,
                BranchId = publicScopeBranchId,
                BranchName = AsSafeDisplayString(scope.BranchName),
                Total = items.Count,
                Items = items
            });
        }
        catch (Exception)
        {
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { Success = false, Code = "TRANSFER_LIST_FAILED", Message = "Unable to load stock transfers for your branch." });
        }
    }

    [HttpPost("{id:int}/accept")]
    public async Task<IActionResult> Accept(int id, CancellationToken ct = default)
    {
        var scope = await ResolvePharmacistScopeAsync(ct);
        if (!scope.Ok)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { Success = false, Code = "PHARMACIST_BRANCH_REQUIRED", Message = "No active pharmacist assignment for this pharmacy branch." });

        if (id <= 0)
            return BadRequest(new { Success = false, Code = "INVALID_TRANSFER_ID", Message = "A valid transfer ID is required." });

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var item = await _db.StockTransfers
                .FirstOrDefaultAsync(x =>
                    x.Id == id &&
                    x.PharmacyId == scope.PharmacyId &&
                    x.ToBranchId == scope.BranchId, ct);

            if (item == null)
                return NotFound(new { Success = false, Code = "TRANSFER_NOT_FOUND", Message = "Stock transfer was not found for your branch." });

            // Idempotency: repeated accept returns already-received result without incrementing stock twice.
            var existingReceiptTx = await _db.StockTransactions.AsNoTracking()
                .AnyAsync(t => t.ReferenceType == "StockTransfer" &&
                               t.ReferenceId == item.Id &&
                               t.TransactionType == "BranchTransferIn", ct);

            if (item.Status == "Received" && existingReceiptTx)
            {
                var currentInv = await _db.Inventories.AsNoTracking()
                    .FirstOrDefaultAsync(i => i.PharmacyId == scope.PharmacyId &&
                                              i.BranchId == scope.BranchId &&
                                              i.MedicineId == item.MedicineId, ct);

                await transaction.CommitAsync(ct);
                return Ok(new
                {
                    Success = true,
                    AlreadyAccepted = true,
                    Message = "Stock transfer was already accepted.",
                    Transfer = new { item.Id, TransferId = item.Id, item.Status, item.CompletedAt },
                    Inventory = currentInv == null ? null : new
                    {
                        currentInv.MedicineId,
                        currentInv.CurrentStock,
                        currentInv.AvailableStock
                    }
                });
            }

            if (item.Status != "Dispatched")
                return Conflict(new { Success = false, Code = "TRANSFER_NOT_DISPATCHED", Message = "Only dispatched transfers can be accepted." });

            if (existingReceiptTx)
                return Conflict(new { Success = false, Code = "TRANSFER_ALREADY_RECEIVED", Message = "Transfer receipt transaction already exists." });

            var dispatchTxExists = await _db.StockTransactions.AsNoTracking()
                .AnyAsync(t => t.ReferenceType == "StockTransfer" &&
                               t.ReferenceId == item.Id &&
                               t.TransactionType == "BranchTransferOut", ct);
            if (!dispatchTxExists)
                return Conflict(new { Success = false, Code = "DISPATCH_TRANSACTION_MISSING", Message = "Source dispatch transaction was not found." });

            // Destination Inventory (never touch source inventory here; Dispatch already decremented it).
            var inventory = await _db.Inventories.FirstOrDefaultAsync(x =>
                x.PharmacyId == scope.PharmacyId &&
                x.BranchId == scope.BranchId &&
                x.MedicineId == item.MedicineId, ct);

            if (inventory == null)
            {
                inventory = new Inventory
                {
                    PharmacyId = scope.PharmacyId,
                    BranchId = scope.BranchId,
                    MedicineId = item.MedicineId,
                    CurrentStock = 0,
                    AvailableStock = 0,
                    ReservedStock = 0,
                    LastUpdated = DateTime.UtcNow
                };
                _db.Inventories.Add(inventory);
                await _db.SaveChangesAsync(ct);
            }

            inventory.CurrentStock += item.Quantity;
            inventory.AvailableStock += item.Quantity;
            inventory.LastUpdated = DateTime.UtcNow;

            int? targetBatchId = null;
            if (item.MedicineBatchId.HasValue)
            {
                var sourceBatch = await _db.MedicineBatches.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Id == item.MedicineBatchId.Value, ct);
                if (sourceBatch == null)
                    return Conflict(new { Success = false, Code = "SOURCE_BATCH_NOT_FOUND", Message = "Source batch metadata was not found." });

                var targetBatch = await _db.MedicineBatches.FirstOrDefaultAsync(x =>
                    x.InventoryId == inventory.Id &&
                    x.BatchNumber == sourceBatch.BatchNumber, ct);

                if (targetBatch == null)
                {
                    targetBatch = new MedicineBatch
                    {
                        InventoryId = inventory.Id,
                        SupplierId = sourceBatch.SupplierId,
                        BatchNumber = sourceBatch.BatchNumber,
                        ManufactureDate = sourceBatch.ManufactureDate,
                        ExpiryDate = sourceBatch.ExpiryDate,
                        PurchasePrice = sourceBatch.PurchasePrice,
                        SellingPrice = sourceBatch.SellingPrice,
                        GST = sourceBatch.GST,
                        QuantityReceived = item.Quantity,
                        RemainingQuantity = item.Quantity
                    };
                    _db.MedicineBatches.Add(targetBatch);
                    await _db.SaveChangesAsync(ct);
                }
                else
                {
                    targetBatch.QuantityReceived += item.Quantity;
                    targetBatch.RemainingQuantity += item.Quantity;
                }

                targetBatchId = targetBatch.Id;
            }

            var now = DateTime.UtcNow;
            item.Status = "Received";
            item.CompletedAt = now;

            _db.StockTransactions.Add(new StockTransaction
            {
                PharmacyId = scope.PharmacyId,
                BranchId = scope.BranchId,
                MedicineId = item.MedicineId,
                MedicineBatchId = targetBatchId,
                TransactionType = "BranchTransferIn",
                Quantity = item.Quantity,
                BalanceStock = inventory.CurrentStock,
                ReferenceType = "StockTransfer",
                ReferenceId = item.Id,
                CreatedByUserId = UserId,
                Remarks = string.IsNullOrWhiteSpace(item.Notes)
                    ? $"Accepted by Pharmacist #{UserId}"
                    : item.Notes,
                TransactionDate = now
            });

            // Mark destination pharmacist's stock-transfer notifications as read.
            var relatedNotifs = await _db.PharmacyNotifications
                .Where(n => n.ReferenceType == "StockTransfer" &&
                            n.ReferenceId == item.Id &&
                            n.UserId == UserId &&
                            !n.IsRead)
                .ToListAsync(ct);
            foreach (var n in relatedNotifs)
            {
                n.IsRead = true;
                n.ReadAt = now;
            }

            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            if (_notifications != null)
                try { await _notifications.NotifyStockTransferEventAsync(item.Id, "Received", ct); } catch { }
            if (_realtime != null)
                try { await _realtime.PublishReportsChangedAsync(scope.PharmacyId, scope.BranchId, new[] { "inventory", "stock-transfers", "notifications" }, ct); } catch { }

            return Ok(new
            {
                Success = true,
                AlreadyAccepted = false,
                Message = "Stock transfer accepted and destination inventory updated.",
                Transfer = new
                {
                    item.Id,
                    TransferId = item.Id,
                    item.Status,
                    item.CompletedAt,
                    AcceptedByUserId = UserId
                },
                Inventory = new
                {
                    inventory.MedicineId,
                    inventory.CurrentStock,
                    inventory.AvailableStock
                }
            });
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(ct);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { Success = false, Code = "TRANSFER_ACCEPT_FAILED", Message = "Unable to accept stock transfer." });
        }
    }
}
