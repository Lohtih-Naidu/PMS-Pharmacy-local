using System.ComponentModel.DataAnnotations.Schema;

namespace AuthDemo.Models;

[Table("welcome_email_logs")]
public class WelcomeEmailLog
{
    public int Id { get; set; }
    public int PharmacistId { get; set; }
    public string RecipientEmail { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending"; // Pending, Sent, Failed
    public string? ProviderMessageId { get; set; }
    public int RetryCount { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
}
