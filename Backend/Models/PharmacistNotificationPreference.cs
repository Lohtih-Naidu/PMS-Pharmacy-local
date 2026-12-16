namespace AuthDemo.Models;

public sealed class PharmacistNotificationPreference
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public bool NewPrescriptions { get; set; } = true;
    public bool PendingPrescriptions { get; set; } = true;
    public bool MedicineStock { get; set; } = true;
    public bool LowStock { get; set; } = true;
    public bool ExpiryAlerts { get; set; } = true;
    public bool PaymentNotifications { get; set; } = true;
    public bool ReturnNotifications { get; set; } = true;
    public bool SystemNotifications { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
