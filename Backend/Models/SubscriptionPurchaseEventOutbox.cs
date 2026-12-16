using System.ComponentModel.DataAnnotations;

namespace AuthDemo.Models;

public sealed class SubscriptionPurchaseEventOutbox
{
    public const string StatusPending = "Pending";
    public const string StatusDelivered = "Delivered";
    public const string StatusDeadLetter = "DeadLetter";

    public int Id { get; set; }
    [MaxLength(160)] public string EventKey { get; set; } = "";
    public int SubscriptionRequestId { get; set; }
    [MaxLength(32)] public string EventType { get; set; } = "SubscriptionPurchased";
    [MaxLength(100)] public string ConfirmedPaymentId { get; set; } = "";
    public long PaidAmountPaise { get; set; }
    [MaxLength(10)] public string Currency { get; set; } = "INR";
    [MaxLength(50)] public string? PaymentMethod { get; set; }
    [MaxLength(32)] public string PaymentProvider { get; set; } = "Cashfree";
    [MaxLength(20)] public string PaymentEnvironment { get; set; } = "sandbox";
    public DateTime PaidAt { get; set; }
    public bool IsHistoricalBackfill { get; set; }
    [MaxLength(16)] public string Status { get; set; } = StatusPending;
    public int AttemptCount { get; set; }
    [MaxLength(500)] public string? LastError { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
}
