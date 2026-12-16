using System.Security.Cryptography;
using System.Data;
using AuthDemo.Data;
using AuthDemo.Models;
using AuthDemo.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AuthDemo.Controllers;

public sealed class BranchPaymentSettingsDto
{
    [Required, MaxLength(200)] public string MerchantName { get; set; } = "";
    [Required] public string Environment { get; set; } = "Test";
    [MaxLength(120)] public string? CashfreeAppId { get; set; }
    [MaxLength(512)] public string? CashfreeSecretKey { get; set; }
    [MaxLength(512)] public string? CashfreeWebhookSecret { get; set; }
    public bool Cash { get; set; } = true;
    public bool Upi { get; set; } = true;
    public bool Card { get; set; } = true;
    public bool? CreditCard { get; set; }
    public bool? DebitCard { get; set; }
    public bool? NetBanking { get; set; }
    public bool BankTransfer { get; set; } = true;
    public bool AllowPartialPayments { get; set; } = true;
}

[ApiController]
[Route("api/payment-settings/branches")]
[Authorize(Roles = "PharmacyAdmin")]
public sealed class BranchPaymentSettingsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly PharmacyWorkflowAccess _access;
    private readonly PmsCashfreeSupport _gateway;
    public BranchPaymentSettingsController(AppDbContext db, PharmacyWorkflowAccess access, PmsCashfreeSupport gateway)
    { _db = db; _access = access; _gateway = gateway; }

    [HttpGet]
    public async Task<IActionResult> List()
    {
        if (!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var uid)) return Forbid();
        var admin = await _db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == uid && x.IsActive && x.Role == "PharmacyAdmin" && x.AccountStatus == "Active");
        if (admin?.PharmacyId is not int pharmacy) return Forbid();
        if (!await _access.CanAsync(uid, "Settings", "View")) return Forbid();
        var branches = await _db.Branches.AsNoTracking().Where(x => x.PharmacyId == pharmacy && x.IsActive)
            .Join(_db.PharmacyBranchIdentities, b => b.Id, i => i.ExistingBranchId, (b,i) => new { b, i })
            .Where(x => x.i.PharmacyId == pharmacy).Select(x => new { x.i.BranchId, x.b.Name, x.b.Id }).ToListAsync();
        var merchant = await _db.BranchGatewaySettings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.PharmacyId == pharmacy && x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId);
        return Ok(new { data = new { items = branches.Select(x => new { branchId = x.BranchId, branchName = x.Name,
            configured = merchant != null, merchantName = merchant == null ? null : merchant.MerchantName }).ToList() } });
    }

    [HttpGet("{branchId:int}")]
    [HttpGet("/api/payment-settings/pharmacy")]
    public async Task<IActionResult> Get(int? branchId = null)
    {
        var a = await MerchantScope(branchId);
        if (a.Error != null) return StatusCode(403, new { message = a.Error });
        if (!await _access.CanAsync(a.User, "Settings", "View")) return Forbid();
        var s = await _db.BranchGatewaySettings.AsNoTracking().FirstOrDefaultAsync(x => x.PharmacyId == a.Pharmacy && x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId);
        if (s == null) return Ok(new { data = new { branchId, configured = false } });
        return Ok(new { data = new { branchId, configured = true, provider = "Cashfree", s.MerchantName, s.Environment, cashfreeAppId = s.KeyId,
            credentialsConfigured = !string.IsNullOrEmpty(s.EncryptedKeySecret), webhookConfigured = !string.IsNullOrEmpty(s.EncryptedWebhookSecret),
            isVerified = s.IsVerified, verifiedAt = s.VerifiedAt, activeVersionId = s.ActiveVersionId,
            methods = new { cash = s.CashEnabled, upi = s.UpiEnabled, card = s.CardEnabled, creditCard = s.CardEnabled && (s.CreditCardEnabled ?? true),
                debitCard = s.CardEnabled && (s.DebitCardEnabled ?? true), netBanking = s.NetBankingEnabled,
                bankTransfer = s.BankEnabled },
            allowPartialPayments = s.PartialPaymentsEnabled, s.UpdatedAt } });
    }

    [HttpPut("{branchId:int}")]
    [HttpPut("/api/payment-settings/pharmacy")]
    public async Task<IActionResult> Put([FromBody] BranchPaymentSettingsDto dto, int? branchId = null, CancellationToken ct = default)
    {
        var a = await MerchantScope(branchId);
        if (a.Error != null) return StatusCode(403, new { message = a.Error });
        if (!await _access.CanAsync(a.User, "Settings", "Edit")) return Forbid();
        var normalizedEnv = PmsCashfreeSupport.NormalizeEnvironment(dto.Environment);
        if (string.IsNullOrWhiteSpace(dto.MerchantName) || normalizedEnv is not ("Test" or "Live"))
            return BadRequest(new { message = "MerchantName and environment (Test or Live) are required." });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var s = await _db.BranchGatewaySettings.FirstOrDefaultAsync(x => x.PharmacyId == a.Pharmacy && x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId, ct);
        var newSettings = s == null;
        s ??= new BranchGatewaySettings { PharmacyId = a.Pharmacy, BranchId = PmsCashfreeSupport.SharedMerchantBranchId };

        var envChanged = !newSettings && !string.Equals(normalizedEnv, s.Environment, StringComparison.Ordinal);
        if (envChanged && (string.IsNullOrWhiteSpace(dto.CashfreeAppId) || string.IsNullOrWhiteSpace(dto.CashfreeSecretKey)))
            return BadRequest(new { code = "GATEWAY_CREDENTIALS_REQUIRED", message = "Supply both Cashfree App ID and Secret Key when switching between Test and Live environments." });

        var effectiveKeyId = !string.IsNullOrWhiteSpace(dto.CashfreeAppId) ? dto.CashfreeAppId.Trim() : s.KeyId;
        var keyIdChanged = !newSettings && !string.Equals(effectiveKeyId, s.KeyId, StringComparison.Ordinal);
        var merchantChanged = envChanged || keyIdChanged;
        var previousApiSecret = s.EncryptedKeySecret;
        if (merchantChanged && !newSettings && !string.IsNullOrEmpty(previousApiSecret) &&
            string.IsNullOrWhiteSpace(dto.CashfreeSecretKey))
            return BadRequest(new { code = "GATEWAY_CREDENTIALS_REQUIRED", message = "Supply the API secret for the new Cashfree account or environment." });

        var apiSecretChanged = SecretChanged(dto.CashfreeSecretKey, previousApiSecret);
        var webhookSecretChanged = SecretChanged(dto.CashfreeWebhookSecret, s.EncryptedWebhookSecret);
        var credentialsChanged = newSettings || merchantChanged || apiSecretChanged || webhookSecretChanged;

        string? plainApiSecret = null;
        if (!string.IsNullOrWhiteSpace(dto.CashfreeSecretKey))
        {
            plainApiSecret = dto.CashfreeSecretKey.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(s.EncryptedKeySecret))
        {
            try { plainApiSecret = _gateway.Decrypt(s.EncryptedKeySecret); }
            catch (Exception ex) when (ex is FormatException or CryptographicException or InvalidOperationException)
            {
                return StatusCode(503, new { code = CashfreeGatewayErrorCode.CredentialDecryptionFailed, message = "Stored Cashfree secret could not be decrypted. Supply a new Secret Key.", traceId = HttpContext.TraceIdentifier });
            }
        }

        try
        {
            if (apiSecretChanged || (merchantChanged && !string.IsNullOrWhiteSpace(dto.CashfreeSecretKey)))
            {
                s.EncryptedKeySecret = _gateway.Encrypt(plainApiSecret!);
                if (string.IsNullOrEmpty(s.EncryptedWebhookSecret) || s.EncryptedWebhookSecret == previousApiSecret || merchantChanged)
                    s.EncryptedWebhookSecret = s.EncryptedKeySecret;
            }
            if (webhookSecretChanged || (merchantChanged && !string.IsNullOrWhiteSpace(dto.CashfreeWebhookSecret)))
                s.EncryptedWebhookSecret = _gateway.Encrypt(dto.CashfreeWebhookSecret!.Trim());
        }
        catch (InvalidOperationException)
        {
            return StatusCode(503, new { code = CashfreeGatewayErrorCode.CredentialDecryptionFailed, message = "Gateway encryption key is not configured on the server.", traceId = HttpContext.TraceIdentifier });
        }

        s.KeyId = effectiveKeyId;
        if ((dto.Upi || dto.Card || (dto.NetBanking ?? s.NetBankingEnabled)) && (string.IsNullOrWhiteSpace(s.KeyId) || string.IsNullOrWhiteSpace(s.EncryptedKeySecret)))
            return BadRequest(new { message = "Cashfree credentials are required to enable UPI or card." });

        var isVerified = s.IsVerified;
        var verifiedAt = s.VerifiedAt;
        if (credentialsChanged || normalizedEnv == "Live")
        {
            if (string.IsNullOrWhiteSpace(s.KeyId) || string.IsNullOrWhiteSpace(plainApiSecret))
                return BadRequest(new { code = "GATEWAY_CREDENTIALS_REQUIRED", message = "Cashfree App ID and Secret Key are required." });
            try
            {
                await _gateway.ProbeCredentialsAsync(normalizedEnv, s.KeyId, plainApiSecret, ct);
                isVerified = true;
                verifiedAt = DateTime.UtcNow;
            }
            catch (CashfreeGatewayException ex)
            {
                return StatusCode(ex.HttpStatus, new
                {
                    success = false,
                    code = ex.Code,
                    message = ex.Message,
                    environment = normalizedEnv,
                    traceId = HttpContext.TraceIdentifier
                });
            }
        }

        s.MerchantName = dto.MerchantName.Trim(); s.Environment = normalizedEnv;
        s.CashEnabled = dto.Cash; s.UpiEnabled = dto.Upi; s.CardEnabled = dto.Card; s.BankEnabled = dto.BankTransfer;
        s.CreditCardEnabled = dto.CreditCard ?? s.CreditCardEnabled;
        s.DebitCardEnabled = dto.DebitCard ?? s.DebitCardEnabled;
        s.NetBankingEnabled = dto.NetBanking ?? s.NetBankingEnabled;
        s.PartialPaymentsEnabled = dto.AllowPartialPayments;
        s.IsVerified = isVerified;
        s.VerifiedAt = verifiedAt;
        s.UpdatedAt = DateTime.UtcNow;
        if (newSettings) _db.BranchGatewaySettings.Add(s);
        await _db.SaveChangesAsync(ct);

        if (credentialsChanged || !s.ActiveVersionId.HasValue)
        {
            await _db.BranchGatewaySettingsVersions
                .Where(v => v.GatewaySettingsId == s.Id && v.IsActive)
                .ExecuteUpdateAsync(set => set.SetProperty(v => v.IsActive, false), ct);

            var version = new BranchGatewaySettingsVersion
            {
                GatewaySettingsId = s.Id,
                PharmacyId = s.PharmacyId,
                Environment = s.Environment,
                KeyId = s.KeyId,
                EncryptedKeySecret = s.EncryptedKeySecret,
                EncryptedWebhookSecret = s.EncryptedWebhookSecret,
                MerchantIdentityFingerprint = PmsCashfreeSupport.MerchantFingerprint(s.Environment, s.KeyId),
                IsVerified = isVerified,
                VerifiedAt = verifiedAt,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };
            _db.BranchGatewaySettingsVersions.Add(version);
            await _db.SaveChangesAsync(ct);
            s.ActiveVersionId = version.Id;
            await _db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return Ok(new { data = new { branchId, configured = true, provider = "Cashfree", s.MerchantName, s.Environment,
            isVerified = s.IsVerified, verifiedAt = s.VerifiedAt, activeVersionId = s.ActiveVersionId,
            webhookRoute = $"/api/payments/gateway/webhook/{s.WebhookRoutingKey}",
            note = "Keep the webhook secret private. Configure this route in the shared pharmacy Cashfree account." } });
    }
    private bool SecretChanged(string? supplied, string stored)
    {
        if (string.IsNullOrWhiteSpace(supplied)) return false;
        if (string.IsNullOrWhiteSpace(stored)) return true;
        try
        {
            return !string.Equals(supplied.Trim(), _gateway.Decrypt(stored), StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or InvalidOperationException)
        {
            return true;
        }
    }

    private async Task<(int User, int Pharmacy, string? Error)> MerchantScope(int? branchId)
    {
        if (branchId.HasValue)
        {
            var scope = await _access.ResolveAsync(User, branchId);
            return (scope.User, scope.Pharmacy, scope.Error);
        }

        if (!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id))
            return (0, 0, "Invalid pharmacy admin.");
        var pharmacy = await _db.Users.Where(x => x.Id == id && x.IsActive && x.Role == "PharmacyAdmin" && x.AccountStatus == "Active")
            .Select(x => x.PharmacyId).SingleOrDefaultAsync();
        return pharmacy is int pharmacyId ? (id, pharmacyId, null) : (id, 0, "Pharmacy is not assigned.");
    }
}
