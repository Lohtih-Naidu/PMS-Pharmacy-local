using System.ComponentModel.DataAnnotations;

namespace AuthDemo.Models;

public sealed class PharmacistWorkspacePreference
{
    public int Id { get; set; }
    public int UserId { get; set; }
    [MaxLength(16)] public string ColorMode { get; set; } = "light";
    [MaxLength(32)] public string ThemeId { get; set; } = "teal";
    [MaxLength(16)] public string? CustomColor { get; set; }
    [MaxLength(10)] public string Language { get; set; } = "en";
    [MaxLength(120)] public string DefaultLandingPage { get; set; } = "/pharmacist/dashboard";
    [MaxLength(20)] public string TableDensity { get; set; } = "comfortable";
    public int ItemsPerPage { get; set; } = 10;
    public bool ShowGreetingCard { get; set; } = true;
    public bool ShowQuickActions { get; set; } = true;
    public bool AutoRefreshDashboard { get; set; } = true;
    public bool HighlightUrgentAlerts { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
