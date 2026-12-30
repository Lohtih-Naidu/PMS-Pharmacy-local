using System.Security.Claims;
using System.Text.Json;
using AuthDemo.Data;
using AuthDemo.Helpers;
using AuthDemo.Models;
using AuthDemo.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Controllers;

[ApiController]
[Authorize(Roles = "PharmacyAdmin")]
public sealed class AdminNotificationsController(
    AppDbContext db,
    AdminNotificationService notificationService) : ControllerBase
{
    public sealed record UpdateAdminNotificationSettingsDto(
        bool LowStockInApp = true,
        bool LowStockEmail = true,
        bool OutOfStockInApp = true,
        bool OutOfStockEmail = true,
        bool NearExpiryInApp = true,
        bool NearExpiryEmail = true,
        bool ExpiredStockInApp = true,
        bool ExpiredStockEmail = true,
        bool PurchaseOrderInApp = true,
        bool PurchaseOrderEmail = true,
        bool StockTransferInApp = true,
        bool StockTransferEmail = true,
        int ExpiryWarningDays = 30);

    private async Task<(User? Admin, IActionResult? Error)> GetActiveAdminAsync(CancellationToken ct)
    {
        var rawId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(rawId, out var adminId) || adminId <= 0)
            return (null, Unauthorized(new { success = false, message = "Invalid session." }));

        var admin = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == adminId && u.IsActive && u.Role == "PharmacyAdmin" && u.PharmacyId.HasValue, ct);

        if (admin == null)
            return (null, StatusCode(403, new { success = false, message = "Active pharmacy assignment required." }));

        return (admin, null);
    }

    private IQueryable<PharmacyNotification> VisibleToAdmin(User admin)
    {
        var pharmacyId = admin.PharmacyId!.Value;
        var branchId = admin.BranchId;
        return db.PharmacyNotifications.Where(n =>
            (n.RecipientRole == null) &&
            (!n.PharmacyId.HasValue || n.PharmacyId == pharmacyId) &&
            ((n.RecipientType == "All") ||
             (n.RecipientType == "User" && n.UserId == admin.Id) ||
             (n.RecipientType == "Branch" && n.BranchId.HasValue &&
              db.Branches.Any(b => b.Id == n.BranchId.Value && b.PharmacyId == pharmacyId &&
                                   (!branchId.HasValue || b.Id == branchId.Value)))));
    }

    private IQueryable<ScopedNotificationRow> ScopedQuery(User admin)
    {
        var adminId = admin.Id;
        return from n in VisibleToAdmin(admin).AsNoTracking()
               join state in db.PharmacyNotificationUserStates.AsNoTracking().Where(s => s.UserId == adminId)
                   on n.Id equals state.NotificationId into states
               from state in states.DefaultIfEmpty()
               where state == null || !state.IsDeleted
               select new ScopedNotificationRow
               {
                   Id = n.Id,
                   Title = n.Title,
                   Message = n.Message,
                   NotificationType = n.NotificationType ?? n.Category ?? "General",
                   Severity = n.Severity ?? "Normal",
                   PharmacyId = n.PharmacyId,
                   BranchId = n.BranchId,
                   ReferenceType = n.ReferenceType,
                   ReferenceId = n.ReferenceId,
                   DeduplicationKey = n.DeduplicationKey,
                   MetadataJson = n.MetadataJson,
                   IsRead = state == null ? n.IsRead : state.IsRead,
                   ReadAt = state == null ? n.ReadAt : state.ReadAt,
                   CreatedAt = n.CreatedAt
               };
    }

    private sealed class ScopedNotificationRow
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Message { get; set; } = "";
        public string NotificationType { get; set; } = "General";
        public string Severity { get; set; } = "Normal";
        public int? PharmacyId { get; set; }
        public int? BranchId { get; set; }
        public string? ReferenceType { get; set; }
        public int? ReferenceId { get; set; }
        public string? DeduplicationKey { get; set; }
        public string? MetadataJson { get; set; }
        public bool IsRead { get; set; }
        public DateTime? ReadAt { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    [HttpGet("/api/admin/notification-settings")]
    public async Task<IActionResult> GetSettings(CancellationToken ct)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        var s = await db.AdminNotificationSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.AdminId == admin!.Id, ct);

        return Ok(new
        {
            success = true,
            adminEmail = admin!.Email,
            lowStockInApp = s?.LowStockInApp ?? true,
            lowStockEmail = s?.LowStockEmail ?? true,
            outOfStockInApp = s?.OutOfStockInApp ?? true,
            outOfStockEmail = s?.OutOfStockEmail ?? true,
            nearExpiryInApp = s?.NearExpiryInApp ?? true,
            nearExpiryEmail = s?.NearExpiryEmail ?? true,
            expiredStockInApp = s?.ExpiredStockInApp ?? true,
            expiredStockEmail = s?.ExpiredStockEmail ?? true,
            purchaseOrderInApp = s?.PurchaseOrderInApp ?? true,
            purchaseOrderEmail = s?.PurchaseOrderEmail ?? true,
            stockTransferInApp = s?.StockTransferInApp ?? true,
            stockTransferEmail = s?.StockTransferEmail ?? true,
            expiryWarningDays = s?.ExpiryWarningDays ?? 30,
            updatedAt = s is not null ? DateTime.SpecifyKind(s.UpdatedAt, DateTimeKind.Utc) : (DateTime?)null
        });
    }

    [HttpPut("/api/admin/notification-settings")]
    public async Task<IActionResult> SaveSettings(
        [FromBody] UpdateAdminNotificationSettingsDto dto,
        CancellationToken ct)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        if (dto.ExpiryWarningDays is < 1 or > 365)
            return BadRequest(new { success = false, message = "expiryWarningDays must be between 1 and 365." });

        var now = DateTime.UtcNow;
        var s = await db.AdminNotificationSettings.SingleOrDefaultAsync(x => x.AdminId == admin!.Id, ct);
        if (s == null)
        {
            s = new AdminNotificationSetting { AdminId = admin!.Id };
            db.AdminNotificationSettings.Add(s);
        }

        s.LowStockInApp = dto.LowStockInApp;
        s.LowStockEmail = dto.LowStockEmail;
        s.OutOfStockInApp = dto.OutOfStockInApp;
        s.OutOfStockEmail = dto.OutOfStockEmail;
        s.NearExpiryInApp = dto.NearExpiryInApp;
        s.NearExpiryEmail = dto.NearExpiryEmail;
        s.ExpiredStockInApp = dto.ExpiredStockInApp;
        s.ExpiredStockEmail = dto.ExpiredStockEmail;
        s.PurchaseOrderInApp = dto.PurchaseOrderInApp;
        s.PurchaseOrderEmail = dto.PurchaseOrderEmail;
        s.StockTransferInApp = dto.StockTransferInApp;
        s.StockTransferEmail = dto.StockTransferEmail;
        s.ExpiryWarningDays = dto.ExpiryWarningDays;
        s.UpdatedAt = now;

        await db.SaveChangesAsync(ct);
        return Ok(new { success = true, message = "Notification settings saved successfully" });
    }

    [EnableRateLimiting("PublicSubscriptionWrites")]
    [HttpPost("/api/admin/notification-settings/test-email")]
    public async Task<IActionResult> TestEmail(CancellationToken ct)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        if (string.IsNullOrWhiteSpace(admin!.Email))
            return BadRequest(new { success = false, message = "No registered email address found for your admin account." });

        var outboxId = await notificationService.QueueTestEmailAsync(admin, ct);
        var sent = await notificationService.TryDeliverEmailOutboxAsync(outboxId, ct);

        var outbox = await db.NotificationEmailOutboxes.AsNoTracking()
            .Where(x => x.Id == outboxId)
            .Select(x => new { x.Status, x.AttemptCount, x.LastError, x.SentAt, x.NextAttemptAt })
            .FirstOrDefaultAsync(ct);

        var emailStatus = sent
            ? "Sent"
            : !string.IsNullOrWhiteSpace(outbox?.LastError)
                ? "Failed"
                : outbox?.Status ?? "Pending";

        return Ok(new
        {
            success = true,
            outboxId,
            emailStatus,
            attemptCount = outbox?.AttemptCount ?? 0,
            sentAt = outbox?.SentAt,
            nextAttemptAt = outbox?.NextAttemptAt,
            error = sent ? null : outbox?.LastError,
            message = sent
                ? "Test email sent successfully"
                : !string.IsNullOrWhiteSpace(outbox?.LastError)
                    ? $"Test email delivery failed and was queued for retry: {outbox.LastError}"
                    : "Test email queued successfully"
        });
    }

    [HttpGet("/api/admin/notification-settings/email-status")]
    public async Task<IActionResult> EmailStatus([FromQuery] int take = 20, CancellationToken ct = default)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        take = Math.Clamp(take, 1, 50);
        var items = await db.NotificationEmailOutboxes.AsNoTracking()
            .Where(x => x.PharmacyId == admin!.PharmacyId && x.RecipientUserId == admin.Id)
            .OrderByDescending(x => x.Id)
            .Take(take)
            .Select(x => new
            {
                x.Id,
                x.NotificationType,
                x.RecipientEmail,
                x.Subject,
                x.Status,
                x.AttemptCount,
                x.LastError,
                x.SentAt,
                x.NextAttemptAt,
                x.CreatedAt
            })
            .ToListAsync(ct);

        return Ok(new { success = true, items });
    }

    [HttpGet("/api/admin/notifications")]
    public async Task<IActionResult> List(
        [FromQuery] string? type = null,
        [FromQuery] bool? isRead = null,
        [FromQuery] int? branchId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var baseQuery = ScopedQuery(admin!);
        var query = baseQuery;

        if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            var t = type.Trim();
            query = query.Where(n => n.NotificationType == t);
        }

        if (isRead.HasValue)
            query = query.Where(n => n.IsRead == isRead.Value);

        if (branchId.HasValue)
        {
            if (branchId.Value <= 0)
                return BadRequest(new { success = false, message = "branchId must be positive." });

            var internalBranchId = await db.PharmacyBranchIdentities.AsNoTracking()
                .Where(x => x.PharmacyId == admin!.PharmacyId && x.BranchId == branchId.Value)
                .Select(x => (int?)x.ExistingBranchId)
                .FirstOrDefaultAsync(ct) ?? branchId.Value;

            query = query.Where(n => n.BranchId == internalBranchId);
        }

        var totalCount = await query.CountAsync(ct);
        var unreadCount = await baseQuery.CountAsync(n => !n.IsRead, ct);

        var rows = await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var pharmacyId = admin!.PharmacyId!.Value;
        var pharmacyName = await db.Pharmacies.AsNoTracking()
            .Where(p => p.Id == pharmacyId)
            .Select(p => p.Name)
            .FirstOrDefaultAsync(ct) ?? "Pharmacy";

        var branchMap = await db.Branches.AsNoTracking()
            .Where(b => b.PharmacyId == pharmacyId)
            .ToDictionaryAsync(b => b.Id, b => b.Name, ct);

        var publicBranchMap = await db.PharmacyBranchIdentities.AsNoTracking()
            .Where(x => x.PharmacyId == pharmacyId)
            .ToDictionaryAsync(x => x.ExistingBranchId, x => x.BranchId, ct);

        var dedupeKeys = rows
            .Where(r => !string.IsNullOrWhiteSpace(r.DeduplicationKey))
            .Select(r => $"{r.DeduplicationKey}:u{admin.Id}")
            .Distinct()
            .ToList();

        var emailStatuses = dedupeKeys.Count == 0
            ? new Dictionary<string, string>()
            : await db.NotificationEmailOutboxes.AsNoTracking()
                .Where(o => dedupeKeys.Contains(o.DeduplicationKey))
                .ToDictionaryAsync(o => o.DeduplicationKey, o => o.Status, ct);

        var items = rows.Select(r =>
        {
            string? medicineName = null;
            string? batchNumber = null;
            int? availableQuantity = null;
            string? expiryDate = null;
            int? daysToExpiry = null;

            if (!string.IsNullOrWhiteSpace(r.MetadataJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(r.MetadataJson);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("medicineName", out var mn)) medicineName = mn.GetString();
                    if (root.TryGetProperty("batchNumber", out var bn)) batchNumber = bn.GetString();
                    if (root.TryGetProperty("availableQuantity", out var aq) && aq.TryGetInt32(out var aqVal)) availableQuantity = aqVal;
                    if (root.TryGetProperty("expiryDate", out var ed)) expiryDate = ed.GetString();
                    if (root.TryGetProperty("daysToExpiry", out var dte) && dte.TryGetInt32(out var dteVal)) daysToExpiry = dteVal;
                }
                catch { }
            }

            string? emailStatus = null;
            if (!string.IsNullOrWhiteSpace(r.DeduplicationKey) &&
                emailStatuses.TryGetValue($"{r.DeduplicationKey}:u{admin.Id}", out var st))
            {
                emailStatus = st;
            }

            int? publicBranchId = r.BranchId.HasValue && publicBranchMap.TryGetValue(r.BranchId.Value, out var pub)
                ? pub
                : r.BranchId;

            return new
            {
                r.Id,
                r.Title,
                r.Message,
                r.NotificationType,
                r.Severity,
                PharmacyId = r.PharmacyId ?? pharmacyId,
                PharmacyName = pharmacyName,
                BranchId = publicBranchId,
                BranchName = r.BranchId.HasValue && branchMap.TryGetValue(r.BranchId.Value, out var bName) ? bName : null,
                r.ReferenceType,
                r.ReferenceId,
                MedicineName = medicineName,
                BatchNumber = batchNumber,
                AvailableQuantity = availableQuantity,
                ExpiryDate = expiryDate,
                DaysToExpiry = daysToExpiry,
                r.IsRead,
                ReadAt = r.ReadAt.HasValue ? DateTime.SpecifyKind(r.ReadAt.Value, DateTimeKind.Utc) : (DateTime?)null,
                EmailStatus = emailStatus,
                CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc)
            };
        }).ToList();

        return Ok(new { items, page, pageSize, totalCount, unreadCount });
    }

    [HttpGet("/api/admin/notifications/unread-count")]
    public async Task<IActionResult> UnreadCount(CancellationToken ct)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        var unreadCount = await ScopedQuery(admin!).CountAsync(n => !n.IsRead, ct);
        return Ok(new { unreadCount });
    }

    [HttpGet("/api/admin/notifications/summary")]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        var rows = await ScopedQuery(admin!)
            .Select(n => new { n.IsRead, n.Severity, n.NotificationType })
            .ToListAsync(ct);

        return Ok(new
        {
            totalNotifications = rows.Count,
            unreadNotifications = rows.Count(r => !r.IsRead),
            criticalNotifications = rows.Count(r => r.Severity == "Critical"),
            lowStockAlerts = rows.Count(r => r.NotificationType == "LowStock"),
            outOfStockAlerts = rows.Count(r => r.NotificationType == "OutOfStock"),
            nearExpiryAlerts = rows.Count(r => r.NotificationType == "NearExpiry"),
            expiredStockAlerts = rows.Count(r => r.NotificationType == "ExpiredStock"),
            purchaseOrderAlerts = rows.Count(r => r.NotificationType == "PurchaseOrder"),
            stockTransferAlerts = rows.Count(r => r.NotificationType == "StockTransfer")
        });
    }

    [HttpPatch("/api/admin/notifications/{id:int}/read")]
    public async Task<IActionResult> MarkRead(int id, CancellationToken ct)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        var notification = await VisibleToAdmin(admin!).AsNoTracking().FirstOrDefaultAsync(n => n.Id == id, ct);
        if (notification == null)
            return NotFound(new { success = false, message = "Notification not found." });

        var state = await db.PharmacyNotificationUserStates
            .FirstOrDefaultAsync(s => s.NotificationId == id && s.UserId == admin!.Id, ct);
        if (state?.IsDeleted == true)
            return NotFound(new { success = false, message = "Notification not found." });

        var now = DateTime.UtcNow;
        if (state == null)
        {
            state = new PharmacyNotificationUserState
            {
                NotificationId = id,
                UserId = admin!.Id,
                IsRead = true,
                ReadAt = notification.IsRead ? notification.ReadAt ?? now : now
            };
            db.PharmacyNotificationUserStates.Add(state);
        }
        else if (!state.IsRead)
        {
            state.IsRead = true;
            state.ReadAt = now;
        }

        await db.SaveChangesAsync(ct);
        return Ok(new { success = true, notification = new { notification.Id, state.IsRead, state.ReadAt } });
    }

    [HttpPatch("/api/admin/notifications/read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var (admin, error) = await GetActiveAdminAsync(ct);
        if (error != null) return error;

        var ids = await ScopedQuery(admin!).Where(n => !n.IsRead).Select(n => n.Id).ToListAsync(ct);
        if (ids.Count == 0)
            return Ok(new { success = true, updatedCount = 0 });

        var now = DateTime.UtcNow;
        foreach (var chunk in ids.Chunk(500))
        {
            var existing = await db.PharmacyNotificationUserStates
                .Where(s => s.UserId == admin!.Id && chunk.Contains(s.NotificationId))
                .ToDictionaryAsync(s => s.NotificationId, ct);

            foreach (var id in chunk)
            {
                if (existing.TryGetValue(id, out var state))
                {
                    state.IsRead = true;
                    state.ReadAt = now;
                }
                else
                {
                    db.PharmacyNotificationUserStates.Add(new PharmacyNotificationUserState
                    {
                        NotificationId = id,
                        UserId = admin!.Id,
                        IsRead = true,
                        ReadAt = now
                    });
                }
            }
            await db.SaveChangesAsync(ct);
        }

        return Ok(new { success = true, updatedCount = ids.Count });
    }
}
