using System.Data;
using System.Security.Cryptography;
using System.Text;
using AuthDemo.Data;
using AuthDemo.Models;
using AuthDemo.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Controllers;

[ApiController]
[Authorize(Roles = "PharmacyAdmin,Pharmacist")]
[Route("api/pharmacy/mobile-capture")]
public sealed class MobilePrescriptionCaptureController : ControllerBase
{
    private static readonly TimeSpan PairingTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SessionTtl = TimeSpan.FromMinutes(5);

    private readonly AppDbContext _db;
    private readonly PharmacyWorkflowAccess _access;
    private readonly PharmacyEvidenceService _evidenceService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<MobilePrescriptionCaptureController> _logger;

    public MobilePrescriptionCaptureController(
        AppDbContext db,
        PharmacyWorkflowAccess access,
        PharmacyEvidenceService evidenceService,
        IConfiguration configuration,
        ILogger<MobilePrescriptionCaptureController> logger)
    {
        _db = db;
        _access = access;
        _evidenceService = evidenceService;
        _configuration = configuration;
        _logger = logger;
    }

    public sealed record RedeemPairingDto(string Secret, string? DisplayName, string? Platform, string? PushToken);
    public sealed record CreateSessionDto(int DraftId, string DeviceId, string? IdempotencyKey);
    public sealed record ClaimSessionDto(string Version);

    [HttpPost("pairings")]
    public async Task<IActionResult> CreatePairing([FromQuery] int? branchId, CancellationToken ct)
    {
        var a = await _access.ResolveAsync(User, branchId, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });
        if (!await _access.CanAsync(a.User, "Prescriptions", "Create"))
            return StatusCode(403, new { code = "PERMISSION_DENIED", message = "Prescriptions Create permission required." });

        var now = DateTime.UtcNow;
        var pairingId = CreateOpaqueId("pair");
        var secret = CreateSecretToken();
        var secretHash = HashSecret(secret);

        var pairing = new PharmacyCapturePairing
        {
            PairingId = pairingId,
            SecretHash = secretHash,
            PharmacyId = a.Pharmacy,
            BranchId = a.Branch,
            PharmacistUserId = a.User,
            CreatedAt = now,
            ExpiresAt = now.Add(PairingTtl)
        };

        _db.PharmacyCapturePairings.Add(pairing);
        await _db.SaveChangesAsync(ct);

        var webBase = (_configuration["MobileCapture:PublicWebBaseUrl"]
            ?? _configuration["PharmacyFrontend:LoginUrl"]
            ?? "").Trim();
        string bootstrapLink;
        if (Uri.TryCreate(webBase, UriKind.Absolute, out var baseUri))
        {
            var root = $"{baseUri.Scheme}://{baseUri.Authority}";
            bootstrapLink = $"{root}/mobile-capture/pair/{pairingId}#secret={Uri.EscapeDataString(secret)}";
        }
        else
        {
            bootstrapLink = $"/mobile-capture/pair/{pairingId}#secret={Uri.EscapeDataString(secret)}";
        }

        Response.Headers.CacheControl = "no-store, private";
        return StatusCode(201, new
        {
            data = new
            {
                pairingId,
                bootstrapLink,
                expiresAt = DateTime.SpecifyKind(pairing.ExpiresAt, DateTimeKind.Utc)
            }
        });
    }

    [HttpPost("pairings/{pairingId}/redeem")]
    public async Task<IActionResult> RedeemPairing(string pairingId, [FromBody] RedeemPairingDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pairingId) || string.IsNullOrWhiteSpace(dto.Secret))
            return BadRequest(new { code = "INVALID_PAIRING_INPUT", message = "Pairing ID and secret are required." });

        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });
        if (!await _access.CanAsync(a.User, "Prescriptions", "Create"))
            return StatusCode(403, new { code = "PERMISSION_DENIED", message = "Prescriptions Create permission required." });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var pairing = await _db.PharmacyCapturePairings
            .FirstOrDefaultAsync(x => x.PairingId == pairingId.Trim(), ct);

        if (pairing == null || pairing.PharmacyId != a.Pharmacy || pairing.BranchId != a.Branch || pairing.PharmacistUserId != a.User)
            return NotFound(new { code = "PAIRING_NOT_FOUND", message = "Pairing request not found." });

        if (pairing.RedeemedAt.HasValue)
            return Conflict(new { code = "PAIRING_ALREADY_REDEEMED", message = "This pairing code has already been used." });

        var now = DateTime.UtcNow;
        if (pairing.ExpiresAt <= now)
            return StatusCode(410, new { code = "PAIRING_EXPIRED", message = "This pairing code has expired. Generate a new QR code." });

        if (!FixedTimeEqualsHex(pairing.SecretHash, HashSecret(dto.Secret.Trim())))
            return StatusCode(403, new { code = "INVALID_PAIRING_SECRET", message = "Invalid pairing secret." });

        pairing.RedeemedAt = now;

        var deviceId = CreateOpaqueId("dev");
        var credential = CreateSecretToken();
        var displayName = string.IsNullOrWhiteSpace(dto.DisplayName) ? "Mobile Device" : dto.DisplayName.Trim();
        if (displayName.Length > 120) displayName = displayName[..120];
        var platform = string.IsNullOrWhiteSpace(dto.Platform) ? "Web" : dto.Platform.Trim();
        if (platform.Length > 40) platform = platform[..40];

        var device = new PharmacyCaptureDevice
        {
            DeviceId = deviceId,
            PharmacyId = a.Pharmacy,
            BranchId = a.Branch,
            PharmacistUserId = a.User,
            DisplayName = displayName,
            Platform = platform,
            CredentialHash = HashSecret(credential),
            CredentialVersion = 1,
            PushToken = string.IsNullOrWhiteSpace(dto.PushToken) ? null : dto.PushToken.Trim()[..Math.Min(512, dto.PushToken.Trim().Length)],
            PairedAt = now,
            LastSeenAt = now
        };

        _db.PharmacyCaptureDevices.Add(device);
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        Response.Headers.CacheControl = "no-store, private";
        return Ok(new
        {
            data = new
            {
                deviceId = device.DeviceId,
                deviceCredential = credential,
                credentialVersion = device.CredentialVersion,
                displayName = device.DisplayName,
                platform = device.Platform,
                pairedAt = DateTime.SpecifyKind(device.PairedAt, DateTimeKind.Utc)
            }
        });
    }

    [HttpGet("devices")]
    public async Task<IActionResult> ListDevices([FromQuery] int? branchId, CancellationToken ct)
    {
        var a = await _access.ResolveAsync(User, branchId, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });

        var cutoff = DateTime.UtcNow.AddMinutes(-2);
        var items = await _db.PharmacyCaptureDevices.AsNoTracking()
            .Where(x => x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch && x.RevokedAt == null)
            .OrderByDescending(x => x.LastSeenAt)
            .Select(x => new
            {
                x.DeviceId,
                x.DisplayName,
                x.Platform,
                x.CredentialVersion,
                pairedAt = DateTime.SpecifyKind(x.PairedAt, DateTimeKind.Utc),
                lastSeenAt = DateTime.SpecifyKind(x.LastSeenAt, DateTimeKind.Utc),
                isOnline = x.LastSeenAt >= cutoff
            })
            .ToListAsync(ct);

        Response.Headers.CacheControl = "no-store, private";
        return Ok(new { data = new { items, total = items.Count } });
    }

    [HttpDelete("devices/{deviceId}")]
    public async Task<IActionResult> RevokeDevice(string deviceId, CancellationToken ct)
    {
        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var device = await _db.PharmacyCaptureDevices
            .FirstOrDefaultAsync(x => x.DeviceId == deviceId && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch, ct);

        if (device == null)
            return NotFound(new { code = "DEVICE_NOT_FOUND", message = "Paired device not found." });

        var now = DateTime.UtcNow;
        if (!device.RevokedAt.HasValue)
        {
            device.RevokedAt = now;
            var openSessions = await _db.PharmacyPrescriptionCaptureSessions
                .Where(s => s.DeviceId == device.DeviceId && s.PharmacistUserId == a.User &&
                            (s.State == PharmacyPrescriptionCaptureSession.StatePending || s.State == PharmacyPrescriptionCaptureSession.StateClaimed))
                .ToListAsync(ct);

            foreach (var s in openSessions)
            {
                s.State = PharmacyPrescriptionCaptureSession.StateCancelled;
                s.OpenDraftId = null;
                s.CancelledAt = now;
                s.Version++;
                AddOutboxEvent("capture.cancelled", s, now);
            }

            await _db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return Ok(new { data = new { deviceId = device.DeviceId, revoked = true } });
    }

    [HttpPost("sessions")]
    public async Task<IActionResult> CreateSession([FromBody] CreateSessionDto dto, CancellationToken ct)
    {
        var idempotencyKey = (Request.Headers["Idempotency-Key"].FirstOrDefault() ?? dto.IdempotencyKey ?? "").Trim();
        if (dto.DraftId <= 0 || string.IsNullOrWhiteSpace(dto.DeviceId) || idempotencyKey.Length is 0 or > 100)
            return BadRequest(new { code = "INVALID_SESSION_REQUEST", message = "draftId, deviceId, and Idempotency-Key (max 100 chars) are required." });

        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });
        if (!await _access.CanAsync(a.User, "Prescriptions", "Edit"))
            return StatusCode(403, new { code = "PERMISSION_DENIED", message = "Prescriptions Edit permission required." });

        var requestHash = HashSecret($"{dto.DraftId}:{dto.DeviceId.Trim()}");

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var replay = await _db.PharmacyPrescriptionCaptureSessions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PharmacistUserId == a.User && x.IdempotencyKey == idempotencyKey, ct);
        if (replay != null)
        {
            if (!string.Equals(replay.RequestHash, requestHash, StringComparison.Ordinal))
                return Conflict(new { code = "IDEMPOTENCY_KEY_REUSED", message = "Idempotency-Key was already used with different parameters." });
            return Ok(new { data = await BuildSessionDtoAsync(replay, ct) });
        }

        var draft = await _db.PharmacyPrescriptionDrafts
            .FirstOrDefaultAsync(x => x.Id == dto.DraftId && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch && x.CreatedByUserId == a.User, ct);
        if (draft == null)
            return NotFound(new { code = "DRAFT_NOT_FOUND", message = "Prescription draft not found." });
        if (draft.Status != "Draft")
            return Conflict(new { code = "DRAFT_ALREADY_SUBMITTED", message = "Cannot start capture on a submitted draft." });

        var device = await _db.PharmacyCaptureDevices.AsNoTracking()
            .FirstOrDefaultAsync(x => x.DeviceId == dto.DeviceId.Trim() && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch, ct);
        if (device == null || device.RevokedAt.HasValue)
            return NotFound(new { code = "DEVICE_UNAVAILABLE", message = "Selected mobile device is not paired or has been revoked." });

        var now = DateTime.UtcNow;
        var existingOpen = await _db.PharmacyPrescriptionCaptureSessions
            .FirstOrDefaultAsync(x => x.OpenDraftId == dto.DraftId, ct);
        if (existingOpen != null)
        {
            existingOpen.State = existingOpen.ExpiresAt <= now
                ? PharmacyPrescriptionCaptureSession.StateExpired
                : PharmacyPrescriptionCaptureSession.StateCancelled;
            if (existingOpen.State == PharmacyPrescriptionCaptureSession.StateCancelled)
                existingOpen.CancelledAt = now;
            existingOpen.OpenDraftId = null;
            existingOpen.Version++;
            AddOutboxEvent(existingOpen.State == PharmacyPrescriptionCaptureSession.StateExpired ? "capture.expired" : "capture.cancelled", existingOpen, now);
            await _db.SaveChangesAsync(ct);
        }

        var session = new PharmacyPrescriptionCaptureSession
        {
            SessionId = CreateOpaqueId("cap"),
            PharmacyId = a.Pharmacy,
            BranchId = a.Branch,
            PharmacistUserId = a.User,
            DeviceId = device.DeviceId,
            DraftId = draft.Id,
            OpenDraftId = draft.Id,
            State = PharmacyPrescriptionCaptureSession.StatePending,
            CreatedAt = now,
            ExpiresAt = now.Add(SessionTtl),
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            Version = 1
        };

        _db.PharmacyPrescriptionCaptureSessions.Add(session);
        AddOutboxEvent("capture.requested", session, now);
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        Response.Headers.CacheControl = "no-store, private";
        return StatusCode(201, new { data = await BuildSessionDtoAsync(session, ct) });
    }

    [HttpGet("sessions/{sessionId}")]
    public async Task<IActionResult> GetSession(string sessionId, CancellationToken ct)
    {
        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });

        var session = await _db.PharmacyPrescriptionCaptureSessions
            .FirstOrDefaultAsync(x => x.SessionId == sessionId && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch, ct);
        if (session == null)
            return NotFound(new { code = "SESSION_NOT_FOUND", message = "Capture session not found." });

        await ExpireIfPastDueAsync(session, ct);
        Response.Headers.CacheControl = "no-store, private";
        return Ok(new { data = await BuildSessionDtoAsync(session, ct) });
    }

    [HttpGet("devices/{deviceId}/sessions")]
    public async Task<IActionResult> ListDeviceSessions(string deviceId, [FromQuery] string? state = "open", CancellationToken ct = default)
    {
        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });

        var device = await _db.PharmacyCaptureDevices
            .FirstOrDefaultAsync(x => x.DeviceId == deviceId && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch, ct);
        if (device == null || device.RevokedAt.HasValue)
            return NotFound(new { code = "DEVICE_UNAVAILABLE", message = "Device not found or revoked." });

        if (VerifyDeviceCredentialHeaderIfPresent(device) is IActionResult credError)
            return credError;

        var now = DateTime.UtcNow;
        device.LastSeenAt = now;

        var query = _db.PharmacyPrescriptionCaptureSessions
            .Where(x => x.DeviceId == deviceId && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch);

        if (string.Equals(state, "open", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(x => x.State == PharmacyPrescriptionCaptureSession.StatePending || x.State == PharmacyPrescriptionCaptureSession.StateClaimed);
        }

        var sessions = await query.OrderByDescending(x => x.CreatedAt).Take(20).ToListAsync(ct);
        foreach (var s in sessions)
        {
            await ExpireIfPastDueAsync(s, ct, saveChanges: false);
        }
        await _db.SaveChangesAsync(ct);

        var openItems = sessions
            .Where(s => !string.Equals(state, "open", StringComparison.OrdinalIgnoreCase) ||
                        s.State is PharmacyPrescriptionCaptureSession.StatePending or PharmacyPrescriptionCaptureSession.StateClaimed)
            .Select(s => new
            {
                s.SessionId,
                s.DraftId,
                s.State,
                expiresAt = DateTime.SpecifyKind(s.ExpiresAt, DateTimeKind.Utc),
                version = EncodeVersion(s.Version)
            })
            .ToList();

        Response.Headers.CacheControl = "no-store, private";
        return Ok(new { data = new { items = openItems, total = openItems.Count } });
    }

    [HttpPost("sessions/{sessionId}/claim")]
    public async Task<IActionResult> ClaimSession(string sessionId, [FromBody] ClaimSessionDto dto, CancellationToken ct)
    {
        if (!TryDecodeVersion(dto.Version, out var expectedVersion))
            return BadRequest(new { code = "INVALID_VERSION", message = "Valid session version is required." });

        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });
        if (!await _access.CanAsync(a.User, "Prescriptions", "Edit"))
            return StatusCode(403, new { code = "PERMISSION_DENIED", message = "Prescriptions Edit permission required." });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var session = await _db.PharmacyPrescriptionCaptureSessions
            .FirstOrDefaultAsync(x => x.SessionId == sessionId && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch, ct);
        if (session == null)
            return NotFound(new { code = "SESSION_NOT_FOUND", message = "Capture session not found." });

        var device = await _db.PharmacyCaptureDevices
            .FirstOrDefaultAsync(x => x.DeviceId == session.DeviceId && x.PharmacistUserId == a.User, ct);
        if (device == null || device.RevokedAt.HasValue)
            return StatusCode(403, new { code = "DEVICE_REVOKED", message = "Paired device has been revoked." });

        if (VerifyDeviceCredentialHeaderIfPresent(device) is IActionResult credError)
            return credError;

        var now = DateTime.UtcNow;
        device.LastSeenAt = now;

        if (session.ExpiresAt <= now && session.State is PharmacyPrescriptionCaptureSession.StatePending or PharmacyPrescriptionCaptureSession.StateClaimed)
        {
            session.State = PharmacyPrescriptionCaptureSession.StateExpired;
            session.OpenDraftId = null;
            session.Version++;
            AddOutboxEvent("capture.expired", session, now);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return StatusCode(410, new { code = "SESSION_EXPIRED", message = "Capture session has expired." });
        }

        if (session.State == PharmacyPrescriptionCaptureSession.StateExpired)
            return StatusCode(410, new { code = "SESSION_EXPIRED", message = "Capture session has expired." });

        if (session.State != PharmacyPrescriptionCaptureSession.StatePending)
            return Conflict(new { code = "SESSION_NOT_PENDING", message = $"Capture session is already {session.State}." });

        if (session.Version != expectedVersion)
            return Conflict(new { code = "STALE_VERSION", message = "Session state changed; refresh and retry." });

        session.State = PharmacyPrescriptionCaptureSession.StateClaimed;
        session.ClaimedAt = now;
        session.Version++;
        AddOutboxEvent("capture.claimed", session, now);

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Ok(new { data = await BuildSessionDtoAsync(session, ct) });
    }

    [HttpPost("sessions/{sessionId}/photo")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PharmacyEvidenceService.MaxImageBytes + 100_000)]
    public async Task<IActionResult> UploadSessionPhoto(
        string sessionId,
        [FromForm] IFormFile file,
        [FromForm] string? version,
        CancellationToken ct)
    {
        var idempotencyKey = (Request.Headers["Idempotency-Key"].FirstOrDefault() ?? "").Trim();
        if (idempotencyKey.Length is 0 or > 100)
            return BadRequest(new { code = "MISSING_IDEMPOTENCY_KEY", message = "Idempotency-Key header (max 100 chars) is required." });

        if (!TryDecodeVersion(version, out var expectedVersion))
            return BadRequest(new { code = "INVALID_VERSION", message = "Valid session version is required." });

        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });
        if (!await _access.CanAsync(a.User, "Prescriptions", "Edit"))
            return StatusCode(403, new { code = "PERMISSION_DENIED", message = "Prescriptions Edit permission required." });

        var (validated, validationError) = await _evidenceService.ValidateAndSanitizeAsync(file, ct);
        if (validationError != null)
            return StatusCode(validationError.StatusCode, new { code = validationError.Code, message = validationError.Message });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        var session = await _db.PharmacyPrescriptionCaptureSessions
            .FirstOrDefaultAsync(x => x.SessionId == sessionId && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch, ct);
        if (session == null)
            return NotFound(new { code = "SESSION_NOT_FOUND", message = "Capture session not found." });

        // Idempotent retry handling before version/state rejection
        if (session.State == PharmacyPrescriptionCaptureSession.StateUploaded &&
            string.Equals(session.UploadIdempotencyKey, idempotencyKey, StringComparison.Ordinal))
        {
            if (!string.Equals(session.UploadSha256, validated!.Sha256, StringComparison.OrdinalIgnoreCase))
                return Conflict(new { code = "IDEMPOTENCY_KEY_REUSED", message = "Idempotency-Key was already used with a different image." });

            return Ok(new { data = await BuildSessionDtoAsync(session, ct) });
        }

        var device = await _db.PharmacyCaptureDevices
            .FirstOrDefaultAsync(x => x.DeviceId == session.DeviceId && x.PharmacistUserId == a.User, ct);
        if (device == null || device.RevokedAt.HasValue)
            return StatusCode(403, new { code = "DEVICE_REVOKED", message = "Paired device has been revoked." });

        if (VerifyDeviceCredentialHeaderIfPresent(device) is IActionResult credError)
            return credError;

        var now = DateTime.UtcNow;
        device.LastSeenAt = now;

        if (session.ExpiresAt <= now && session.State is PharmacyPrescriptionCaptureSession.StatePending or PharmacyPrescriptionCaptureSession.StateClaimed)
        {
            session.State = PharmacyPrescriptionCaptureSession.StateExpired;
            session.OpenDraftId = null;
            session.Version++;
            AddOutboxEvent("capture.expired", session, now);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return StatusCode(410, new { code = "SESSION_EXPIRED", message = "Capture session has expired." });
        }

        if (session.State == PharmacyPrescriptionCaptureSession.StateExpired)
            return StatusCode(410, new { code = "SESSION_EXPIRED", message = "Capture session has expired." });

        if (session.State is not (PharmacyPrescriptionCaptureSession.StatePending or PharmacyPrescriptionCaptureSession.StateClaimed))
            return Conflict(new { code = "SESSION_CONSUMED", message = $"Capture session is already {session.State}." });

        if (session.Version != expectedVersion)
            return Conflict(new { code = "STALE_VERSION", message = "Session state changed; refresh and retry." });

        var draft = await _db.PharmacyPrescriptionDrafts
            .FirstOrDefaultAsync(x => x.Id == session.DraftId && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch && x.CreatedByUserId == a.User, ct);
        if (draft == null)
            return NotFound(new { code = "DRAFT_NOT_FOUND", message = "Prescription draft not found." });
        if (draft.Status != "Draft")
            return Conflict(new { code = "DRAFT_ALREADY_SUBMITTED", message = "Prescription draft has already been submitted." });

        var evidence = _evidenceService.CreateEntity(validated!, a.Pharmacy, a.Branch, a.User, "PrescriptionPhoto", draft.Id, null, null);
        await _db.SaveChangesAsync(ct);

        draft.AcceptedEvidenceId = evidence.Id;
        draft.UpdatedAt = now;

        session.State = PharmacyPrescriptionCaptureSession.StateUploaded;
        session.OpenDraftId = null;
        session.UploadedAt = now;
        session.CurrentEvidenceId = evidence.Id;
        session.UploadIdempotencyKey = idempotencyKey;
        session.UploadSha256 = validated!.Sha256;
        session.Version++;
        AddOutboxEvent("capture.uploaded", session, now);

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        _logger.LogInformation("Mobile capture uploaded SessionId={SessionId} DraftId={DraftId} EvidenceId={EvidenceId}",
            session.SessionId, draft.Id, evidence.Id);

        Response.Headers.CacheControl = "no-store, private";
        return Ok(new { data = await BuildSessionDtoAsync(session, ct) });
    }

    [HttpPost("sessions/{sessionId}/cancel")]
    public async Task<IActionResult> CancelSession(string sessionId, CancellationToken ct)
    {
        var a = await _access.ResolveAsync(User, null, null, ct);
        if (a.Error != null) return StatusCode(403, new { code = "FORBIDDEN", message = a.Error });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var session = await _db.PharmacyPrescriptionCaptureSessions
            .FirstOrDefaultAsync(x => x.SessionId == sessionId && x.PharmacistUserId == a.User && x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch, ct);
        if (session == null)
            return NotFound(new { code = "SESSION_NOT_FOUND", message = "Capture session not found." });

        if (session.State == PharmacyPrescriptionCaptureSession.StateCancelled)
            return Ok(new { data = await BuildSessionDtoAsync(session, ct) });

        if (session.State == PharmacyPrescriptionCaptureSession.StateUploaded)
            return Conflict(new { code = "SESSION_ALREADY_UPLOADED", message = "Cannot cancel a completed upload session." });

        var now = DateTime.UtcNow;
        session.State = PharmacyPrescriptionCaptureSession.StateCancelled;
        session.OpenDraftId = null;
        session.CancelledAt = now;
        session.Version++;
        AddOutboxEvent("capture.cancelled", session, now);

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Ok(new { data = await BuildSessionDtoAsync(session, ct) });
    }

    private IActionResult? VerifyDeviceCredentialHeaderIfPresent(PharmacyCaptureDevice device)
    {
        var supplied = Request.Headers["X-Capture-Device-Credential"].FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(supplied))
            return null;

        if (!FixedTimeEqualsHex(device.CredentialHash, HashSecret(supplied)))
            return StatusCode(403, new { code = "INVALID_DEVICE_CREDENTIAL", message = "Device credential is invalid or rotated." });

        return null;
    }

    private async Task ExpireIfPastDueAsync(PharmacyPrescriptionCaptureSession session, CancellationToken ct, bool saveChanges = true)
    {
        var now = DateTime.UtcNow;
        if (session.ExpiresAt <= now &&
            session.State is PharmacyPrescriptionCaptureSession.StatePending or PharmacyPrescriptionCaptureSession.StateClaimed)
        {
            session.State = PharmacyPrescriptionCaptureSession.StateExpired;
            session.OpenDraftId = null;
            session.Version++;
            AddOutboxEvent("capture.expired", session, now);
            if (saveChanges)
                await _db.SaveChangesAsync(ct);
        }
    }

    private void AddOutboxEvent(string eventType, PharmacyPrescriptionCaptureSession session, DateTime occurredAt)
    {
        _db.PharmacyCaptureEventOutboxes.Add(new PharmacyCaptureEventOutbox
        {
            EventId = CreateOpaqueId("evt"),
            EventType = eventType,
            SessionId = session.SessionId,
            DraftId = session.DraftId,
            PharmacyId = session.PharmacyId,
            BranchId = session.BranchId,
            PharmacistUserId = session.PharmacistUserId,
            DeviceId = session.DeviceId,
            State = session.State,
            Version = session.Version,
            OccurredAt = occurredAt
        });
    }

    private async Task<object> BuildSessionDtoAsync(PharmacyPrescriptionCaptureSession session, CancellationToken ct)
    {
        object? evidence = null;
        if (session.CurrentEvidenceId is int evId)
        {
            var ev = await _db.PharmacyUploadedEvidences.AsNoTracking()
                .Where(x => x.Id == evId)
                .Select(x => new { x.Id, x.ContentType, sizeBytes = x.Content.Length })
                .FirstOrDefaultAsync(ct);
            if (ev != null)
            {
                evidence = new
                {
                    evidenceId = ev.Id,
                    imageUrl = $"/api/pharmacy/evidence/{ev.Id}",
                    contentType = ev.ContentType,
                    sizeBytes = ev.sizeBytes
                };
            }
        }

        return new
        {
            sessionId = session.SessionId,
            draftId = session.DraftId,
            deviceId = session.DeviceId,
            state = session.State,
            expiresAt = DateTime.SpecifyKind(session.ExpiresAt, DateTimeKind.Utc),
            version = EncodeVersion(session.Version),
            evidence
        };
    }

    private static string CreateOpaqueId(string prefix) =>
        $"{prefix}_{Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant()}";

    private static string CreateSecretToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string HashSecret(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static bool FixedTimeEqualsHex(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static string EncodeVersion(long version) =>
        Convert.ToBase64String(BitConverter.GetBytes(version));

    private static bool TryDecodeVersion(string? raw, out long version)
    {
        version = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (long.TryParse(raw.Trim(), out version) && version > 0) return true;
        try
        {
            var bytes = Convert.FromBase64String(raw.Trim());
            if (bytes.Length != 8) return false;
            version = BitConverter.ToInt64(bytes, 0);
            return version > 0;
        }
        catch
        {
            return false;
        }
    }
}
