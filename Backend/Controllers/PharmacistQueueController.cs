using System.Text;
using AuthDemo.Data;
using AuthDemo.Helpers;
using AuthDemo.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Controllers;

[ApiController]
[Route("api/pharmacist/prescription-queue")]
[Authorize(Roles = "Pharmacist")]
public sealed class PharmacistQueueController : PharmacyApiControllerBase
{
    private readonly AppDbContext _db;
    private readonly PharmacyPermissionChecker _permissionChecker;

    public PharmacistQueueController(
        AppDbContext db,
        PharmacyPermissionChecker permissionChecker)
    {
        _db = db;
        _permissionChecker = permissionChecker;
    }

    private sealed record QueueRow(
        string QueueKey,
        string Kind,
        int? PrescriptionId,
        int? DraftId,
        string? PatientName,
        string? Priority,
        bool IsUrgent,
        DateTime? ReceivedAt,
        DateTime? UpdatedAt,
        string Status,
        int RemainingQuantity,
        bool CanReview,
        bool CanDispense,
        string Version);

    [HttpGet]
    public async Task<IActionResult> GetQueue(
        [FromQuery] string status = "active",
        [FromQuery] string priority = "all",
        [FromQuery] string? search = null,
        [FromQuery] int? branchId = null,
        [FromQuery] string? cursor = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        Response.Headers.CacheControl = "no-store, private";
        Response.Headers.Pragma = "no-cache";

        var activePharmacist = await _db.Users.AsNoTracking().AnyAsync(u =>
            u.Id == UserId && u.Role == "Pharmacist" && u.IsActive &&
            u.AccountStatus == "Active" &&
            u.PharmacyId == PharmacyId && u.BranchId == BranchId &&
            u.Branch != null && u.Branch.PharmacyId == PharmacyId && u.Branch.IsActive, ct);
        if (!activePharmacist)
            return StatusCode(403, new { success = false, code = "ASSIGNMENT_INVALID", message = "Active pharmacist branch assignment required." });

        if (!await _permissionChecker.HasPermissionAsync(UserId, "Dashboard", "View") ||
            !await _permissionChecker.HasPermissionAsync(UserId, "Prescriptions", "View"))
            return StatusCode(403, new { success = false, code = "PERMISSION_DENIED", message = "Dashboard and Prescriptions View permissions are required." });

        if (branchId.HasValue)
        {
            var mapped = await _db.PharmacyBranchIdentities.AsNoTracking()
                .Where(x => x.PharmacyId == PharmacyId && x.BranchId == branchId.Value)
                .Select(x => (int?)x.ExistingBranchId)
                .FirstOrDefaultAsync(ct);
            if (!mapped.HasValue || mapped.Value != BranchId)
                return StatusCode(403, new { success = false, code = "BRANCH_FORBIDDEN", message = "Requested branch is outside your assignment." });
        }

        var normalizedStatus = (status ?? "active").Trim().ToLowerInvariant();
        if (normalizedStatus is not ("active" or "pending" or "in-progress" or "inprogress"))
            return BadRequest(new { success = false, code = "INVALID_STATUS_FILTER", message = "status must be active, pending, or in-progress." });

        var normalizedPriority = (priority ?? "all").Trim().ToLowerInvariant();
        if (normalizedPriority is not ("all" or "urgent"))
            return BadRequest(new { success = false, code = "INVALID_PRIORITY_FILTER", message = "priority must be all or urgent." });

        pageSize = Math.Clamp(pageSize, 1, 100);
        int offset = Math.Max(0, (Math.Max(1, page) - 1) * pageSize);
        if (!string.IsNullOrWhiteSpace(cursor) && TryDecodeCursor(cursor, out var cursorOffset))
            offset = Math.Max(0, cursorOffset);

        var canDispense = await _permissionChecker.HasPermissionAsync(UserId, "Dispensing", "Edit");
        var todayUtc = DateTime.UtcNow.Date;

        // Active prescriptions in this branch (excluding Dispensed, Cancelled, Expired, or already billed)
        var rxQuery = _db.Prescriptions.AsNoTracking()
            .Where(p => p.PharmacyId == PharmacyId &&
                        p.BranchId == BranchId &&
                        (p.Status == Prescription.StatusPending ||
                         p.Status == "Completed" ||
                         p.Status == Prescription.StatusPartiallyDispensed) &&
                        (!p.ValidUntil.HasValue || p.ValidUntil.Value.Date >= todayUtc) &&
                        !_db.PharmacyBills.Any(b =>
                            b.PharmacyId == PharmacyId &&
                            b.BranchId == BranchId &&
                            b.PrescriptionId == p.Id &&
                            b.PaymentStatus != "Cancelled"));

        var rxRows = await rxQuery
            .Select(p => new
            {
                p.Id,
                PatientName = p.Patient != null ? p.Patient.Name : null,
                p.Priority,
                p.IsUrgent,
                p.ReceivedAt,
                p.CreatedAt,
                p.UpdatedAt,
                p.Status,
                RemainingQuantity = p.Medicines.Sum(m => (int?)(m.Quantity - m.DispensedQuantity)) ?? 0
            })
            .Where(p => p.RemainingQuantity > 0)
            .ToListAsync(ct);

        // Unfinished drafts for this pharmacist (never duplicate submitted drafts)
        var draftRows = await _db.PharmacyPrescriptionDrafts.AsNoTracking()
            .Where(d => d.PharmacyId == PharmacyId &&
                        d.BranchId == BranchId &&
                        d.CreatedByUserId == UserId &&
                        d.Status == "Draft" &&
                        d.SubmittedPrescriptionId == null)
            .Select(d => new
            {
                d.Id,
                d.PatientName,
                d.CreatedAt,
                d.UpdatedAt,
                RemainingQuantity = d.Lines.Sum(l => (int?)l.Quantity) ?? 0
            })
            .ToListAsync(ct);

        var combined = new List<QueueRow>(rxRows.Count + draftRows.Count);
        foreach (var r in rxRows)
        {
            var received = NormalizeUtc(r.ReceivedAt) ?? NormalizeUtc(r.CreatedAt);
            var updated = NormalizeUtc(r.UpdatedAt) ?? received;
            var uiStatus = r.Status == Prescription.StatusPartiallyDispensed ? "InProgress" : "Pending";
            var urgent = r.IsUrgent || string.Equals(r.Priority, "Urgent", StringComparison.OrdinalIgnoreCase);
            var prio = urgent ? "Urgent" : (string.IsNullOrWhiteSpace(r.Priority) ? null : r.Priority.Trim());
            var ver = $"{r.Status}:{r.RemainingQuantity}:{(updated?.Ticks ?? 0)}";

            combined.Add(new QueueRow(
                QueueKey: $"rx:{r.Id}",
                Kind: "prescription",
                PrescriptionId: r.Id,
                DraftId: null,
                PatientName: string.IsNullOrWhiteSpace(r.PatientName) ? null : r.PatientName.Trim(),
                Priority: prio,
                IsUrgent: urgent,
                ReceivedAt: received,
                UpdatedAt: updated,
                Status: uiStatus,
                RemainingQuantity: r.RemainingQuantity,
                CanReview: true,
                CanDispense: canDispense,
                Version: Convert.ToBase64String(Encoding.UTF8.GetBytes(ver))));
        }

        foreach (var d in draftRows)
        {
            var received = NormalizeUtc(d.CreatedAt);
            var updated = NormalizeUtc(d.UpdatedAt) ?? received;
            var ver = $"Draft:{d.RemainingQuantity}:{(updated?.Ticks ?? 0)}";

            combined.Add(new QueueRow(
                QueueKey: $"draft:{d.Id}",
                Kind: "draft",
                PrescriptionId: null,
                DraftId: d.Id,
                PatientName: string.IsNullOrWhiteSpace(d.PatientName) ? null : d.PatientName.Trim(),
                Priority: null,
                IsUrgent: false,
                ReceivedAt: received,
                UpdatedAt: updated,
                Status: "Draft",
                RemainingQuantity: d.RemainingQuantity,
                CanReview: true,
                CanDispense: false,
                Version: Convert.ToBase64String(Encoding.UTF8.GetBytes(ver))));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            combined = combined.Where(x =>
                (x.PatientName != null && x.PatientName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (x.PrescriptionId.HasValue && x.PrescriptionId.Value.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (x.DraftId.HasValue && x.DraftId.Value.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        var counts = new
        {
            all = combined.Count,
            urgent = combined.Count(x => x.IsUrgent),
            inProgress = combined.Count(x => x.Status == "InProgress")
        };

        IEnumerable<QueueRow> filtered = combined;
        if (normalizedStatus == "pending")
            filtered = filtered.Where(x => x.Status == "Pending");
        else if (normalizedStatus is "in-progress" or "inprogress")
            filtered = filtered.Where(x => x.Status == "InProgress");

        if (normalizedPriority == "urgent")
            filtered = filtered.Where(x => x.IsUrgent);

        var ordered = filtered
            .OrderByDescending(x => x.IsUrgent)
            .ThenByDescending(x => x.ReceivedAt.HasValue)
            .ThenByDescending(x => x.ReceivedAt)
            .ThenBy(x => x.Kind)
            .ThenByDescending(x => x.PrescriptionId ?? x.DraftId ?? 0)
            .ToList();

        var pageItems = ordered.Skip(offset).Take(pageSize).Select(x => new
        {
            queueKey = x.QueueKey,
            kind = x.Kind,
            prescriptionId = x.PrescriptionId,
            draftId = x.DraftId,
            patientName = x.PatientName,
            priority = x.Priority,
            receivedAt = x.ReceivedAt,
            updatedAt = x.UpdatedAt,
            status = x.Status,
            remainingQuantity = x.RemainingQuantity,
            canReview = x.CanReview,
            canDispense = x.CanDispense,
            version = x.Version
        }).ToList();

        var nextOffset = offset + pageItems.Count;
        var hasMore = nextOffset < ordered.Count;
        var nextCursor = hasMore ? Convert.ToBase64String(Encoding.UTF8.GetBytes(nextOffset.ToString())) : null;
        var utcNow = DateTime.UtcNow;

        return Ok(new
        {
            success = true,
            data = new
            {
                items = pageItems,
                counts,
                page = (offset / pageSize) + 1,
                pageSize,
                total = ordered.Count,
                nextCursor,
                hasMore,
                snapshotVersion = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{utcNow.Ticks}:{counts.all}:{counts.inProgress}")),
                generatedAt = utcNow
            }
        });
    }

    private static DateTime? NormalizeUtc(DateTime? dt)
    {
        if (!dt.HasValue || dt.Value.Year < 1900) return null;
        return DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc);
    }

    private static bool TryDecodeCursor(string raw, out int offset)
    {
        offset = 0;
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(raw.Trim()));
            return int.TryParse(text, out offset) && offset >= 0;
        }
        catch
        {
            return false;
        }
    }
}
