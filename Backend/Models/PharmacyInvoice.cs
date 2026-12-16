using System.ComponentModel.DataAnnotations;

namespace AuthDemo.Models;

public sealed class PharmacyInvoiceSequence
{
    public int Id { get; set; }
    public int PharmacyId { get; set; }
    public int BranchId { get; set; }
    [MaxLength(16)] public string FinancialYear { get; set; } = "";
    public int NextNumber { get; set; } = 1;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class PharmacyInvoiceSnapshot
{
    public int Id { get; set; }
    public int BillId { get; set; }
    public int PharmacyId { get; set; }
    public int BranchId { get; set; }
    [MaxLength(64)] public string InvoiceNumber { get; set; } = "";
    public DateTime IssuedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(16)] public string FinancialYear { get; set; } = "";
    public int TemplateRevision { get; set; } = 1;
    [MaxLength(24)] public string InvoiceStatus { get; set; } = "Ready";
    public string SnapshotJson { get; set; } = "{}";
    [MaxLength(500)] public string? PdfStoragePath { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
