namespace AuthDemo.Models;

public sealed class PharmacySubscriptionPlan
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int? AmountPaise { get; set; }
    public int BillingIntervalMonths { get; set; }
    public int? BranchLimit { get; set; }
    public bool IsPublished { get; set; }
    public int? PharmacistLimit { get; set; }
    public string? Tagline { get; set; }
    public string? Badge { get; set; }
    public bool Popular { get; set; }
    public string? FeaturesJson { get; set; }
}
