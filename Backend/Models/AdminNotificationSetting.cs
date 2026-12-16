using System.ComponentModel.DataAnnotations;

namespace AuthDemo.Models;

public sealed class AdminNotificationSetting
{
    public int Id { get; set; }
    public int AdminId { get; set; }
    public bool LowStockInApp { get; set; } = true;
    public bool LowStockEmail { get; set; } = true;
    public bool OutOfStockInApp { get; set; } = true;
    public bool OutOfStockEmail { get; set; } = true;
    public bool NearExpiryInApp { get; set; } = true;
    public bool NearExpiryEmail { get; set; } = true;
    public bool ExpiredStockInApp { get; set; } = true;
    public bool ExpiredStockEmail { get; set; } = true;
    public bool PurchaseOrderInApp { get; set; } = true;
    public bool PurchaseOrderEmail { get; set; } = true;
    public bool StockTransferInApp { get; set; } = true;
    public bool StockTransferEmail { get; set; } = true;
    public int ExpiryWarningDays { get; set; } = 30;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class NotificationEmailOutbox
{
    public const string StatusPending = "Pending";
    public const string StatusSent = "Sent";
    public const string StatusDeadLetter = "DeadLetter";

    public int Id { get; set; }
    [MaxLength(180)] public string DeduplicationKey { get; set; } = "";
    public int RecipientUserId { get; set; }
    [MaxLength(256)] public string RecipientEmail { get; set; } = "";
    public int PharmacyId { get; set; }
    public int? BranchId { get; set; }
    [MaxLength(40)] public string NotificationType { get; set; } = "";
    [MaxLength(20)] public string Severity { get; set; } = "Normal";
    [MaxLength(200)] public string Subject { get; set; } = "";
    public string HtmlBody { get; set; } = "";
    [MaxLength(16)] public string Status { get; set; } = StatusPending;
    public int AttemptCount { get; set; }
    [MaxLength(500)] public string? LastError { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
}
