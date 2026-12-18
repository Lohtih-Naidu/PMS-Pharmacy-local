using System.ComponentModel.DataAnnotations;

namespace AuthDemo.Models;

public sealed class PharmacyCaptureDevice
{
    public int Id { get; set; }
    [MaxLength(64)] public string DeviceId { get; set; } = "";
    public int PharmacyId { get; set; }
    public int BranchId { get; set; }
    public int PharmacistUserId { get; set; }
    [MaxLength(120)] public string DisplayName { get; set; } = "";
    [MaxLength(40)] public string Platform { get; set; } = "Web";
    [MaxLength(128)] public string CredentialHash { get; set; } = "";
    public int CredentialVersion { get; set; } = 1;
    [MaxLength(512)] public string? PushToken { get; set; }
    public DateTime PairedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }
}

public sealed class PharmacyCapturePairing
{
    public int Id { get; set; }
    [MaxLength(64)] public string PairingId { get; set; } = "";
    [MaxLength(128)] public string SecretHash { get; set; } = "";
    public int PharmacyId { get; set; }
    public int BranchId { get; set; }
    public int PharmacistUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? RedeemedAt { get; set; }
}

public sealed class PharmacyPrescriptionCaptureSession
{
    public const string StatePending = "Pending";
    public const string StateClaimed = "Claimed";
    public const string StateUploaded = "Uploaded";
    public const string StateCancelled = "Cancelled";
    public const string StateExpired = "Expired";

    public int Id { get; set; }
    [MaxLength(64)] public string SessionId { get; set; } = "";
    public int PharmacyId { get; set; }
    public int BranchId { get; set; }
    public int PharmacistUserId { get; set; }
    [MaxLength(64)] public string DeviceId { get; set; } = "";
    public int DraftId { get; set; }
    // Set to DraftId while Pending/Claimed, null once terminal so a unique index enforces 1 open session per draft across MySQL & SQL Server.
    public int? OpenDraftId { get; set; }
    [MaxLength(24)] public string State { get; set; } = StatePending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? ClaimedAt { get; set; }
    public DateTime? UploadedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public int? CurrentEvidenceId { get; set; }
    [MaxLength(100)] public string IdempotencyKey { get; set; } = "";
    [MaxLength(64)] public string RequestHash { get; set; } = "";
    [MaxLength(100)] public string? UploadIdempotencyKey { get; set; }
    [MaxLength(64)] public string? UploadSha256 { get; set; }
    [ConcurrencyCheck] public long Version { get; set; } = 1;
}

public sealed class PharmacyCaptureEventOutbox
{
    public long Id { get; set; }
    [MaxLength(64)] public string EventId { get; set; } = "";
    [MaxLength(40)] public string EventType { get; set; } = "";
    [MaxLength(64)] public string SessionId { get; set; } = "";
    public int DraftId { get; set; }
    public int PharmacyId { get; set; }
    public int BranchId { get; set; }
    public int PharmacistUserId { get; set; }
    [MaxLength(64)] public string DeviceId { get; set; } = "";
    [MaxLength(24)] public string State { get; set; } = "";
    public long Version { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
    public DateTime? DispatchedAt { get; set; }
    public int Attempts { get; set; }
    [MaxLength(500)] public string? LastError { get; set; }
}
