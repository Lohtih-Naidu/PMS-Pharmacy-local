using System.ComponentModel.DataAnnotations;

namespace AuthDemo.Models;

public sealed class PlatformCashfreeCredentialVersion
{
    public int Id { get; set; }
    [MaxLength(20)] public string Environment { get; set; } = "Test";
    [MaxLength(120)] public string AppId { get; set; } = "";
    public string EncryptedSecret { get; set; } = "";
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class PlatformSubscriptionWebhookEvent
{
    public int Id { get; set; }
    [MaxLength(160)] public string EventId { get; set; } = "";
    [MaxLength(64)] public string EventType { get; set; } = "";
    [MaxLength(64)] public string? OrderId { get; set; }
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}
