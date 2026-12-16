using AuthDemo.Data;
using AuthDemo.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Controllers;

/// <summary>
/// Non-destructive merchant connectivity checks. Branch IDs in routes are public, pharmacy-scoped IDs.
/// Does not create an order, collect money or store a test transaction.
/// </summary>
[ApiController]
[Route("api/payment-settings/branches")]
[Authorize(Roles = "PharmacyAdmin")]
public sealed class BranchGatewayConnectivityController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly PharmacyWorkflowAccess _access;
    private readonly PmsCashfreeSupport _cashfree;

    public BranchGatewayConnectivityController(AppDbContext db, PharmacyWorkflowAccess access, PmsCashfreeSupport cashfree)
    { _db = db; _access = access; _cashfree = cashfree; }

    [HttpGet("{branchId:int}/status")]
    public async Task<IActionResult> Status(int branchId)
    {
        var scope = await _access.ResolveAsync(User, branchId);
        if (scope.Error != null) return StatusCode(403, new { message = scope.Error });
        if (!await _access.CanAsync(scope.User, "Settings", "View")) return Forbid();

        var s = await _db.BranchGatewaySettings.AsNoTracking().FirstOrDefaultAsync(x =>
            x.PharmacyId == scope.Pharmacy && x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId);
        if (s == null) return Ok(new { data = new { branchId, configured = false, credentialsReadyForTest = false } });
        var credentialConfigured = !string.IsNullOrWhiteSpace(s.KeyId) && !string.IsNullOrWhiteSpace(s.EncryptedKeySecret);
        var envMatches = s.Environment is "Test" or "Live";
        return Ok(new { data = new {
            branchId, configured = true, provider = "Cashfree", s.MerchantName, s.Environment,
            isVerified = s.IsVerified, verifiedAt = s.VerifiedAt, activeVersionId = s.ActiveVersionId,
            credentialsReadyForTest = credentialConfigured && envMatches && (s.UpiEnabled || s.CardEnabled || s.NetBankingEnabled),
            credentialConfigured, credentialEnvironmentMatches = envMatches,
            webhookConfigured = !string.IsNullOrWhiteSpace(s.EncryptedWebhookSecret),
            webhookPath = $"/api/payments/gateway/webhook/{s.WebhookRoutingKey}",
            methods = new { cash = s.CashEnabled, upi = s.UpiEnabled, card = s.CardEnabled, creditCard = s.CardEnabled && (s.CreditCardEnabled ?? true),
                debitCard = s.CardEnabled && (s.DebitCardEnabled ?? true), netBanking = s.NetBankingEnabled,
                bankTransfer = s.BankEnabled },
            allowPartialPayments = s.PartialPaymentsEnabled,
            note = "Connectivity and merchant activation must be verified separately; this endpoint never reveals secrets." } });
    }

    [HttpPost("{branchId:int}/verify")]
    public async Task<IActionResult> Verify(int branchId, CancellationToken ct)
    {
        var scope = await _access.ResolveAsync(User, branchId);
        if (scope.Error != null) return StatusCode(403, new { message = scope.Error });
        if (!await _access.CanAsync(scope.User, "Settings", "Edit")) return Forbid();
        var s = await _db.BranchGatewaySettings.FirstOrDefaultAsync(x =>
            x.PharmacyId == scope.Pharmacy && x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId, ct);
        if (s == null || string.IsNullOrWhiteSpace(s.KeyId) || string.IsNullOrWhiteSpace(s.EncryptedKeySecret))
            return Conflict(new { message = "Configure Cashfree App ID and secret for this pharmacy first." });
        try
        {
            var secret = _cashfree.Decrypt(s.EncryptedKeySecret);
            await _cashfree.ProbeCredentialsAsync(s.Environment, s.KeyId, secret, ct);
            var now = DateTime.UtcNow;
            s.IsVerified = true;
            s.VerifiedAt = now;
            if (s.ActiveVersionId.HasValue)
            {
                await _db.BranchGatewaySettingsVersions
                    .Where(v => v.Id == s.ActiveVersionId.Value)
                    .ExecuteUpdateAsync(set => set.SetProperty(v => v.IsVerified, true)
                        .SetProperty(v => v.VerifiedAt, (DateTime?)now), ct);
            }
            await _db.SaveChangesAsync(ct);
            return Ok(new { data = new { branchId, provider = "Cashfree", environment = s.Environment,
                credentialsValid = true, apiAccessVerified = true, isVerified = true, verifiedAt = now,
                note = "Read-only API authentication succeeded. QR, checkout, webhooks and settlement activation must be tested separately." } });
        }
        catch (CashfreeGatewayException ex)
        {
            return StatusCode(ex.HttpStatus, new
            {
                success = false,
                code = ex.Code,
                message = ex.Message,
                environment = s.Environment,
                traceId = HttpContext.TraceIdentifier
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            return StatusCode(503, new
            {
                success = false,
                code = CashfreeGatewayErrorCode.CredentialDecryptionFailed,
                message = "Stored Cashfree credentials could not be decrypted.",
                environment = s.Environment,
                traceId = HttpContext.TraceIdentifier
            });
        }
    }
}
