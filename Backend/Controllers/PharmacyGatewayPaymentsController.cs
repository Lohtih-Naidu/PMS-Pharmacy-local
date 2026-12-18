using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using AuthDemo.Data;
using AuthDemo.Models;
using AuthDemo.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Controllers;

public sealed class PmsGatewayOrderDto
{
    public int BillId { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "upi";
    public bool DirectUpi { get; set; }
    public string IdempotencyKey { get; set; } = "";
}
public sealed class PmsGatewayVerifyDto
{
    public int PaymentAttemptId { get; set; }
}
public sealed class PmsCashDto
{
    public int BillId { get; set; }
    public decimal Amount { get; set; }
    public string IdempotencyKey { get; set; } = "";
    [MaxLength(2000)]
    public string? Notes { get; set; }
}
public sealed class PmsBankTransferDto
{
    public int BillId { get; set; }
    public decimal Amount { get; set; }
    public string Utr { get; set; } = "";
    public string BankName { get; set; } = "";
}
public sealed class PmsBankConfirmDto
{
    public string Decision { get; set; } = "Confirm";
    public string? Notes { get; set; }
}

[ApiController]
[Route("api/payments")]
[Authorize(Roles = "PharmacyAdmin,Pharmacist")]
public sealed class PharmacyGatewayPaymentsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly PharmacyWorkflowAccess _access;
    private readonly PmsCashfreeSupport _cashfree;
    private readonly IWebHostEnvironment _environment;
    private readonly PharmacyInvoiceFinalizationService _invoiceService;
    private readonly IPharmacyRealtimeNotifier _realtime;
    private readonly ILogger<PharmacyGatewayPaymentsController> _logger;
    public PharmacyGatewayPaymentsController(
        AppDbContext db,
        PharmacyWorkflowAccess access,
        PmsCashfreeSupport cashfree,
        IWebHostEnvironment environment,
        PharmacyInvoiceFinalizationService invoiceService,
        IPharmacyRealtimeNotifier realtime,
        ILogger<PharmacyGatewayPaymentsController> logger)
    {
        _db = db;
        _access = access;
        _cashfree = cashfree;
        _environment = environment;
        _invoiceService = invoiceService;
        _realtime = realtime;
        _logger = logger;
    }

    private async Task<(PharmacyBill? Bill, int UserId, string? Error)> BillAccess(int billId, string permission = "View")
    {
        var bill = await _db.PharmacyBills.AsNoTracking().FirstOrDefaultAsync(x => x.Id == billId);
        if (bill == null) return (null, 0, "Bill not found.");
        var a = await _access.ResolveAsync(User, null, bill.BranchId);
        if (a.Error != null || a.Pharmacy != bill.PharmacyId) return (null, 0, "Bill is not accessible.");
        if (!await _access.CanAsync(a.User, "Bills", permission)) return (null, 0, "Bills permission denied.");
        return (bill, a.User, null);
    }
    private async Task<BranchGatewaySettings?> Settings(PharmacyBill bill) =>
        await _db.BranchGatewaySettings.FirstOrDefaultAsync(x => x.PharmacyId == bill.PharmacyId && x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId);

    private async Task<BranchGatewaySettings?> OfflineSettings(PharmacyBill bill, BranchGatewaySettings? sharedSettings) =>
        sharedSettings ?? await _db.BranchGatewaySettings.AsNoTracking().FirstOrDefaultAsync(x =>
            x.PharmacyId == bill.PharmacyId && x.BranchId == bill.BranchId);

    private async Task<decimal> NetPaid(PharmacyBill bill) =>
        await _db.PharmacyPayments.Where(x => x.PharmacyBillId == bill.Id && x.PharmacyId == bill.PharmacyId && x.BranchId == bill.BranchId)
            .SumAsync(x => (decimal?)(x.PaidAmount - x.RefundedAmount)) ?? 0m;

    // All checkout writes take the same bill lock before reading or updating the ledger.
    private Task<PharmacyBill?> LockBill(PharmacyBill bill, CancellationToken ct) =>
        _db.PharmacyBills.FromSqlInterpolated($"""
            SELECT * FROM `PharmacyBills`
            WHERE `Id` = {bill.Id} AND `PharmacyId` = {bill.PharmacyId} AND `BranchId` = {bill.BranchId}
            FOR UPDATE
            """).SingleOrDefaultAsync(ct);

    private Task<PharmacyGatewayAttempt?> BlockingAttempt(PharmacyBill bill, CancellationToken ct) =>
        _db.PharmacyGatewayAttempts
            .Where(x => x.BillId == bill.Id && x.PharmacyId == bill.PharmacyId && x.BranchId == bill.BranchId &&
                (x.CashfreeLinkId != null || x.CashfreeOrderId != null) &&
                (x.Status == "Pending" || x.Status == "ReconciliationRequired"))
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(ct);

    private async Task<decimal> ActiveReservedAmountAsync(PharmacyBill bill, CancellationToken ct) =>
        await _db.PharmacyGatewayAttempts.AsNoTracking()
            .Where(x => x.BillId == bill.Id && x.PharmacyId == bill.PharmacyId && x.BranchId == bill.BranchId &&
                (x.CashfreeLinkId != null || x.CashfreeOrderId != null) &&
                (x.Status == "Pending" || x.Status == "ReconciliationRequired"))
            .SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;

    private async Task<PharmacyGatewayAttempt?> ReconcileBlockingAttemptAsync(
        PharmacyBill bill,
        BranchGatewaySettings? sharedSettings,
        CancellationToken ct)
    {
        var attempt = await BlockingAttempt(bill, ct);
        if (attempt == null) return null;

        if (sharedSettings == null ||
            string.IsNullOrWhiteSpace(sharedSettings.KeyId) ||
            string.IsNullOrWhiteSpace(sharedSettings.EncryptedKeySecret))
        {
            return attempt;
        }

        if (!string.IsNullOrWhiteSpace(attempt.CashfreeOrderId))
        {
            try
            {
                var (version, resolveError) = await ResolveAttemptContextAsync(attempt, ct);
                if (version == null || resolveError != null)
                    return attempt;
                using var client = _cashfree.Client(version);
                var order = await PmsCashfreeOrders.FindAsync(client, attempt.CashfreeOrderId, ct);
                if (order != null)
                {
                    if (string.Equals(order.Status, "PAID", StringComparison.OrdinalIgnoreCase))
                    {
                        attempt.Status = "Captured";
                        _db.PharmacyPayments.Add(new PharmacyPayment
                        {
                            PharmacyId = bill.PharmacyId,
                            BranchId = bill.BranchId,
                            PharmacyBillId = bill.Id,
                            PaymentMode = string.Equals(attempt.Method, "upi", StringComparison.OrdinalIgnoreCase) ? "UPI" : "Online",
                            TransactionId = attempt.CashfreeOrderId,
                            PaidAmount = order.Amount,
                            Status = "Paid",
                            ReceivedByUserId = attempt.CreatedByUserId
                        });
                        var newPaid = await NetPaid(bill) + order.Amount;
                        bill.PaymentStatus = newPaid >= bill.GrandTotal ? "Paid" : "PartiallyPaid";
                        await _db.SaveChangesAsync(ct);
                        return null;
                    }

                    if (order.Status is "EXPIRED" or "TERMINATED" or "FAILED" or "CANCELLED")
                    {
                        attempt.Status = order.Status;
                        await _db.SaveChangesAsync(ct);
                        return null;
                    }
                }
            }
            catch (Exception ex) when (IsGatewayError(ex))
            {
                // Retain reservation when gateway cannot be reached to avoid double collection.
                return attempt;
            }
        }

        return attempt;
    }

    private IActionResult AttemptConflict(PharmacyGatewayAttempt attempt, decimal requestedAmount = 0m,
        decimal outstandingAmount = 0m, decimal reservedAmount = 0m)
    {
        var availableAmount = Math.Max(0m, outstandingAmount - reservedAmount);
        return Conflict(new
        {
            success = false,
            code = "PAYMENT_RESERVATION_CONFLICT",
            message = "Check or reconcile the existing Cashfree attempt before recording another payment.",
            billId = attempt.BillId,
            requestedAmount,
            outstandingAmount,
            reservedAmount,
            availableAmount,
            requiresReconciliation = true,
            paymentAttemptId = attempt.Id,
            attemptStatus = attempt.Status
        });
    }

    [HttpGet("bills/{billId:int}/status")]
    [HttpGet("gateway/invoice-status/{billId:int}")]
    public async Task<IActionResult> BillStatus(int billId)
    {
        var (bill, _, error) = await BillAccess(billId);
        if (error != null) return StatusCode(error == "Bill not found." ? 404 : 403, new { message = error });
        var sharedSettings = await Settings(bill!);
        var offlineSettings = await OfflineSettings(bill!, sharedSettings);
        var gatewayConfigured = sharedSettings != null &&
            !string.IsNullOrWhiteSpace(sharedSettings.KeyId) &&
            !string.IsNullOrWhiteSpace(sharedSettings.EncryptedKeySecret);
        var creditCard = gatewayConfigured && sharedSettings!.CardEnabled && (sharedSettings.CreditCardEnabled ?? true);
        var debitCard = gatewayConfigured && sharedSettings!.CardEnabled && (sharedSettings.DebitCardEnabled ?? true);
        var methods = new
        {
            cash = offlineSettings?.CashEnabled ?? true,
            upi = gatewayConfigured && sharedSettings!.UpiEnabled,
            card = creditCard || debitCard,
            creditCard,
            debitCard,
            netBanking = gatewayConfigured && sharedSettings!.NetBankingEnabled,
            bankTransfer = offlineSettings?.BankEnabled ?? true
        };
        var paid = await NetPaid(bill!);
        var invoiceSnapshot = await _db.PharmacyInvoiceSnapshots.AsNoTracking()
            .Where(x => x.BillId == billId && x.PharmacyId == bill!.PharmacyId && x.BranchId == bill.BranchId)
            .Select(x => new { x.InvoiceStatus, x.InvoiceNumber })
            .FirstOrDefaultAsync();
        return Ok(new { data = new { billId, grandTotal = bill!.GrandTotal, paidAmount = paid, balanceDue = Math.Max(0m, bill.GrandTotal - paid),
            status = paid >= bill.GrandTotal ? "Paid" : paid > 0 ? "PartiallyPaid" : "Pending",
            invoiceStatus = invoiceSnapshot?.InvoiceStatus ?? (paid >= bill.GrandTotal ? "PendingRender" : "Pending"),
            invoiceNumber = invoiceSnapshot?.InvoiceNumber,
            currency = "INR", methods, allowPartialPayments = offlineSettings?.PartialPaymentsEnabled ?? true,
            branchId = await _access.PublicBranchAsync(bill.PharmacyId, bill.BranchId) } });
    }

    [HttpGet("bills/{billId:int}/invoice-pdf")]
    public async Task<IActionResult> InvoicePdf(int billId, CancellationToken ct)
    {
        var traceId = HttpContext.TraceIdentifier;
        if (billId <= 0)
            return BadRequest(new { message = "Invalid bill identifier.", traceId });

        var (bill, _, error) = await BillAccess(billId);
        if (error != null)
            return StatusCode(error == "Bill not found." ? 404 : 403, new { message = error, traceId });

        try
        {
            var snapshot = await _db.PharmacyInvoiceSnapshots.AsNoTracking()
                .FirstOrDefaultAsync(x => x.BillId == billId && x.PharmacyId == bill!.PharmacyId && x.BranchId == bill.BranchId, ct);

            byte[] bytes;
            string fileName;
            if (snapshot is not null)
            {
                bytes = await _invoiceService.RenderFinalizedPdfAsync(snapshot, ct);
                var safeInv = System.Text.RegularExpressions.Regex.Replace(snapshot.InvoiceNumber, @"[^A-Za-z0-9_-]", "-");
                fileName = $"invoice-{safeInv}.pdf";
            }
            else
            {
                var pharmacy = await _db.Pharmacies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bill!.PharmacyId, ct);
                var branch = await _db.Branches.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bill!.BranchId, ct);
                var patient = await _db.Patients.AsNoTracking().FirstOrDefaultAsync(x => x.Id == bill!.PatientId && x.PharmacyId == bill.PharmacyId, ct);
                var items = await _db.PharmacyBillItems.AsNoTracking().Where(x => x.PharmacyBillId == billId).ToListAsync(ct);
                var paid = await NetPaid(bill!);
                bytes = PharmacyInvoiceFinalizationService.RenderDraftPdf(bill!, pharmacy, branch, patient, items, paid);
                fileName = $"draft-bill-{billId}.pdf";
            }

            if (bytes.Length < 5 || bytes[0] != (byte)'%' || bytes[1] != (byte)'P' || bytes[2] != (byte)'D' || bytes[3] != (byte)'F' || bytes[4] != (byte)'-')
            {
                _logger.LogError("Invoice PDF renderer produced invalid output for BillId={BillId}, PharmacyId={PharmacyId}, BranchId={BranchId}, TraceId={TraceId}",
                    billId, bill!.PharmacyId, bill.BranchId, traceId);
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { message = "Invoice PDF generation failed.", traceId });
            }

            Response.Headers.CacheControl = "no-store, private";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["X-Request-Id"] = traceId;
            return File(bytes, "application/pdf", fileName);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (MySqlConnector.MySqlException ex)
        {
            _logger.LogError(ex, "Database error while rendering invoice PDF for BillId={BillId}, PharmacyId={PharmacyId}, BranchId={BranchId}, TraceId={TraceId}",
                billId, bill!.PharmacyId, bill.BranchId, traceId);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Invoice data service is temporarily unavailable.", traceId });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rendering invoice PDF for BillId={BillId}, PharmacyId={PharmacyId}, BranchId={BranchId}, TraceId={TraceId}",
                billId, bill!.PharmacyId, bill.BranchId, traceId);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { message = "Failed to generate invoice PDF.", traceId });
        }
    }

    [HttpGet("bills/{billId:int}/history")]
    public async Task<IActionResult> History(int billId)
    {
        var (bill, _, error) = await BillAccess(billId);
        if (error != null) return StatusCode(error == "Bill not found." ? 404 : 403, new { message = error });
        var rows = await _db.PharmacyPayments.AsNoTracking().Where(x => x.PharmacyBillId == billId && x.PharmacyId == bill!.PharmacyId && x.BranchId == bill.BranchId)
            .OrderByDescending(x => x.PaymentDate)
            .Select(x => new { paymentId = x.Id, x.PaymentMode, x.PaidAmount, x.RefundedAmount, x.TransactionId, x.Status, x.PaymentDate, x.Notes }).ToListAsync();
        return Ok(new { data = new { items = rows, total = rows.Count } });
    }

    [HttpPost("gateway/create-order")]
    [HttpPost("gateway/create-link")]
    public Task<IActionResult> CreateOrder(PmsGatewayOrderDto dto, CancellationToken ct) =>
        CreateLink(dto, dto.Method, ct);

    [HttpPost("gateway/create-qr")]
    public Task<IActionResult> CreateQr(PmsGatewayOrderDto dto, CancellationToken ct) =>
        CreateLink(dto, dto.DirectUpi ? "upi-direct" : "qr", ct);

    [HttpPost("gateway/process-card")]
    public Task<IActionResult> ProcessCard(PmsGatewayOrderDto dto, CancellationToken ct) =>
        CreateLink(dto, dto.Method, ct, cardOnly: true);

    private async Task<IActionResult> CreateLink(PmsGatewayOrderDto dto, string method, CancellationToken ct, bool cardOnly = false)
    {
        var (bill, actorId, error) = await BillAccess(dto.BillId, "Create");
        if (bill == null || error != null)
            return StatusCode(error == "Bill not found." ? 404 : 403, new { message = error });
        var idempotencyKey = dto.IdempotencyKey?.Trim() ?? "";
        var directQr = method == "upi-direct";
        if (directQr && Request.Headers.UserAgent.ToString().Contains("Mobile", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Use the desktop billing console to display a direct UPI QR." });
        var card = method is "card" or "credit_card" or "debit_card";
        if ((cardOnly && !card) || (method is not ("upi" or "qr" or "upi-direct" or "net_banking") && !card) || idempotencyKey.Length is 0 or > 100)
            return BadRequest(new { message = "A supported method and an idempotency key (max 100) are required." });

        var patient = await _db.Patients.AsNoTracking().Where(x => x.Id == bill.PatientId && x.PharmacyId == bill.PharmacyId)
            .Select(x => new { x.Name, x.Phone, x.Email }).SingleOrDefaultAsync(ct);
        if (patient == null || string.IsNullOrWhiteSpace(patient.Phone))
            return BadRequest(new { message = "Add a patient phone number before creating a Cashfree payment link." });

        PharmacyGatewayAttempt attempt;
        BranchGatewaySettings settings;
        string webhookUrl;
        string paymentMethods;
        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
        {
            var lockedBill = await LockBill(bill, ct);
            if (lockedBill == null) return NotFound();
            bill = lockedBill;
            var merchant = await Settings(bill);
            if (merchant == null || string.IsNullOrWhiteSpace(merchant.KeyId) || string.IsNullOrWhiteSpace(merchant.EncryptedKeySecret))
                return Conflict(new { message = "Configure the pharmacy Cashfree merchant first." });
            settings = merchant;
            var creditEnabled = settings.CardEnabled && (settings.CreditCardEnabled ?? true);
            var debitEnabled = settings.CardEnabled && (settings.DebitCardEnabled ?? true);
            paymentMethods = method switch
            {
                "credit_card" => creditEnabled ? "cc" : "",
                "debit_card" => debitEnabled ? "dc" : "",
                "card" => creditEnabled && debitEnabled ? "cc,dc" : creditEnabled ? "cc" : debitEnabled ? "dc" : "",
                "net_banking" => settings.NetBankingEnabled ? "nb" : "",
                _ => settings.UpiEnabled ? "upi" : ""
            };
            if (paymentMethods.Length == 0)
                return Conflict(new { message = "The selected payment option is disabled for this pharmacy." });
            var callback = _cashfree.WebhookUrl($"/api/payments/gateway/webhook/{settings.WebhookRoutingKey}");
            if (callback == null)
                return StatusCode(503, new { message = "Configure PaymentGateway:PublicApiBaseUrl first." });
            webhookUrl = callback;

            var existing = await _db.PharmacyGatewayAttempts.SingleOrDefaultAsync(x => x.PharmacyId == bill.PharmacyId &&
                x.BranchId == bill.BranchId && x.IdempotencyKey == idempotencyKey, ct);
            if (existing != null)
            {
                if (existing.BillId != bill.Id || existing.Amount != dto.Amount || existing.Method != method ||
                    (directQr ? existing.CashfreeOrderId == null : existing.CashfreeLinkId == null) || existing.GatewaySettingsId != settings.Id)
                    return Conflict(new { message = "Idempotency key already used with different payment details." });
                attempt = existing;
            }
            else
            {
                var blockingAttempt = await BlockingAttempt(bill, ct);
                if (blockingAttempt != null) return AttemptConflict(blockingAttempt);
                var validation = await ValidateAmount(bill, settings, dto.Amount);
                if (validation != null)
                    return BadRequest(new { message = validation });
                attempt = new PharmacyGatewayAttempt
                {
                    PharmacyId = bill.PharmacyId, BranchId = bill.BranchId, BillId = bill.Id,
                    CreatedByUserId = actorId, GatewaySettingsId = settings.Id,
                    GatewaySettingsVersionId = settings.ActiveVersionId,
                    GatewayEnvironment = settings.Environment,
                    MerchantIdentityFingerprint = PmsCashfreeSupport.MerchantFingerprint(settings.Environment, settings.KeyId),
                    ProviderType = "Cashfree",
                    IdempotencyKey = idempotencyKey,
                    Amount = dto.Amount, Method = method,
                    CashfreeLinkId = directQr ? null : $"cfbill-{Guid.NewGuid():N}",
                    CashfreeOrderId = directQr ? $"pmsqr-{Guid.NewGuid():N}" : null
                };
                _db.PharmacyGatewayAttempts.Add(attempt);
                await _db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        _db.Entry(attempt).State = EntityState.Detached;

        if (attempt.Status == "Captured")
            return Ok(new { data = new { paymentAttemptId = attempt.Id, attempt.Status } });

        if (attempt.Status != "Pending")
            return Conflict(new { message = "Check the status of this Cashfree attempt before starting another payment.",
                paymentAttemptId = attempt.Id, attempt.Status });

        try
        {
            var (attemptVersion, contextError) = await ResolveAttemptContextAsync(attempt, ct);
            if (attemptVersion == null || contextError != null)
                return GatewayFailureResponse(attempt, contextError ?? new CashfreeGatewayException(
                    CashfreeGatewayErrorCode.EnvironmentMismatch,
                    "This payment attempt cannot be resumed because its original merchant environment could not be verified.",
                    409));
            using var client = _cashfree.Client(attemptVersion);
            if (directQr)
                return await CreateDirectQr(client, attempt, new { customer_id = $"patient-{bill.PatientId}",
                    customer_name = patient.Name, customer_phone = patient.Phone, customer_email = patient.Email }, webhookUrl, ct);
            var link = await PmsCashfreeSupport.GetOrCreateLinkAsync(client, attempt.CashfreeLinkId!, attempt.Amount,
                $"PMS pharmacy bill #{bill.Id}",
                new { customer_name = patient.Name, customer_phone = patient.Phone, customer_email = patient.Email },
                webhookUrl, ct, paymentMethods,
                method == "qr" ? new DateTimeOffset(DateTime.SpecifyKind(attempt.CreatedAt, DateTimeKind.Utc)).AddMinutes(5) : null);
            if (!link.Matches(attempt.CashfreeLinkId!, attempt.Amount))
                return Conflict(new { message = "Cashfree link details do not match this bill." });
            if (link.IsPaid)
                return await ApplyCashfreePayment(attempt.Id, ct);
            if (link.Status != "ACTIVE" || !Uri.TryCreate(link.Url, UriKind.Absolute, out var linkUri) ||
                linkUri.Scheme != Uri.UriSchemeHttps)
                return Conflict(new { message = "Cashfree link is unavailable. Use a new idempotency key for an expired or cancelled link." });

            return Ok(new { data = new
            {
                paymentAttemptId = attempt.Id, attempt.CashfreeLinkId, attempt.Amount, currency = "INR",
                paymentUrl = link.Url, qrImageUrl = method == "qr" ? link.QrCode : null, expiresAt = link.ExpiresAt,
                checkoutType = method == "qr" ? "hosted_link_qr" : "hosted_link", attempt.Status
            } });
        }
        catch (Exception ex) when (IsGatewayError(ex))
        {
            var classified = PmsCashfreeSupport.ClassifyTransportException(ex, ct);
            return GatewayFailureResponse(attempt, classified);
        }
    }

    private async Task<IActionResult> CreateDirectQr(HttpClient client, PharmacyGatewayAttempt attempt,
        object customer, string webhookUrl, CancellationToken ct)
    {
        var reference = attempt.CashfreeOrderId!;
        var expiry = new DateTimeOffset(DateTime.SpecifyKind(attempt.CreatedAt, DateTimeKind.Utc)).AddMinutes(5);
        if (expiry <= DateTimeOffset.UtcNow)
        {
            var previous = await PmsCashfreeOrders.FindAsync(client, reference, ct);
            if (previous?.Matches(reference, attempt.Amount) == true && previous.Status == "PAID")
                return await ApplyCashfreePayment(attempt.Id, ct);
            if (previous != null && previous.Matches(reference, attempt.Amount) &&
                (previous.Status is "EXPIRED" or "TERMINATED"))
                await _db.PharmacyGatewayAttempts.Where(x => x.Id == attempt.Id && x.Status == "Pending")
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, previous.Status == "EXPIRED" ? "ExpiredConfirmed" : "TERMINATED"), ct);
            return Conflict(new { message = "This direct QR has expired. Check its status before starting another payment." });
        }
        var order = await PmsCashfreeOrders.GetOrCreateAsync(client, reference, attempt.Amount, customer, webhookUrl, expiry, ct);
        if (!order.Matches(reference, attempt.Amount))
            return Conflict(new { message = "Cashfree order does not match the original bill payment attempt." });
        if (order.Status == "PAID") return await ApplyCashfreePayment(attempt.Id, ct);
        if (order.Status != "ACTIVE" || order.ExpiresAt is not DateTimeOffset providerExpiry ||
            providerExpiry <= DateTimeOffset.UtcNow || string.IsNullOrWhiteSpace(order.SessionId))
            return Conflict(new { message = "The Cashfree order cannot accept a payment." });

        // Use a separate stable UUID for Order Pay, distinct from Create Order.
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"pms-order-pay:{reference}"));
        var qr = await PmsCashfreeOrders.CreateQrAsync(client, order, new Guid(digest.AsSpan(0, 16)),
            Request.Headers.UserAgent.ToString(), ct);
        return Ok(new { data = new
        {
            orderId = reference, qrId = qr.PaymentId, paymentAttemptId = attempt.Id, attempt.Amount,
            currency = "INR", qrImageUrl = qr.Image, expiresAt = providerExpiry,
            checkoutType = "direct_upi_qr", attempt.Status
        } });
    }

    [HttpGet("gateway/attempts")]
    public async Task<IActionResult> ListAttempts([FromQuery] string? status, [FromQuery] int? branchId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var scope = await _access.ResolveAsync(User, branchId);
        if (scope.Error != null) return StatusCode(403, new { message = scope.Error });
        if (!await _access.CanAsync(scope.User, "Bills", "View")) return Forbid();
        if (page is < 1 or > 100_000 || pageSize is < 1 or > 100)
            return BadRequest(new { message = "Supply a valid page and a page size from 1 to 100." });

        var query = _db.PharmacyGatewayAttempts.AsNoTracking().Where(x =>
            x.PharmacyId == scope.Pharmacy && x.BranchId == scope.Branch &&
            x.GatewaySettingsId != null && (x.CashfreeOrderId != null || x.CashfreeLinkId != null));
        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalizedStatus = status.Trim().ToUpperInvariant();
            query = normalizedStatus == "PENDING"
                ? query.Where(x => x.Status == "Pending" || (x.CashfreeOrderId != null && x.Status == "EXPIRED"))
                : query.Where(x => x.Status.ToUpper() == normalizedStatus);
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new { paymentAttemptId = x.Id, x.BillId, x.Status, x.CreatedAt, x.Amount })
            .ToListAsync(ct);
        var publicBranchId = await _access.PublicBranchAsync(scope.Pharmacy, scope.Branch);
        return Ok(new { data = new { branchId = publicBranchId, page, pageSize, total, items } });
    }

    [HttpGet("gateway/attempts/{id:int}/status")]
    public async Task<IActionResult> AttemptStatus(int id)
    {
        var attempt = await _db.PharmacyGatewayAttempts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (attempt == null) return NotFound();
        var (bill, _, error) = await BillAccess(attempt.BillId);
        if (error != null || bill!.PharmacyId != attempt.PharmacyId || bill.BranchId != attempt.BranchId) return Forbid();
        return Ok(new { data = new { paymentAttemptId = attempt.Id, attempt.BillId, attempt.Amount,
            attempt.Method, attempt.Status, attempt.CreatedAt,
            balanceDue = Math.Max(0m, bill.GrandTotal - await NetPaid(bill)) } });
    }

    [HttpPost("gateway/attempts/{id:int}/resume")]
    public async Task<IActionResult> ResumeAttempt(int id, CancellationToken ct)
    {
        var attempt = await _db.PharmacyGatewayAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (attempt == null) return NotFound(new { message = "Payment attempt not found." });
        var (bill, _, error) = await BillAccess(attempt.BillId, "Create");
        if (error != null || bill == null || bill.PharmacyId != attempt.PharmacyId || bill.BranchId != attempt.BranchId)
            return StatusCode(403, new { message = "You cannot resume this payment attempt." });
        if (attempt.Status == "Captured")
            return Ok(new { data = new { paymentAttemptId = id, status = attempt.Status } });
        if (attempt.Status != "Pending" || attempt.GatewaySettingsId == null ||
            (attempt.CashfreeOrderId == null && attempt.CashfreeLinkId == null))
            return Conflict(new { message = "Check this payment with Cashfree before resuming it.", paymentAttemptId = id, attempt.Status });
        if (bill.PaymentStatus == "Cancelled" || attempt.Amount > Math.Max(0m, bill.GrandTotal - await NetPaid(bill)))
            return Conflict(new { message = "The existing checkout exceeds the remaining bill balance. Ask the administrator to resolve it before collecting payment." });

        // Reuse the original server-side key, method, amount and provider reference.
        // CreateLink validates current permissions/settings and reuses this attempt.
        return await CreateLink(new PmsGatewayOrderDto
        {
            BillId = attempt.BillId,
            Amount = attempt.Amount,
            Method = attempt.Method,
            IdempotencyKey = attempt.IdempotencyKey
        }, attempt.Method, ct);
    }

    [HttpPost("gateway/attempts/{id:int}/reconcile")]
    public async Task<IActionResult> ReconcileAttempt(int id, CancellationToken ct)
    {
        var attempt = await _db.PharmacyGatewayAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (attempt == null)
            return NotFound();
        var (bill, _, error) = await BillAccess(attempt.BillId, "Create");
        if (error != null || bill == null || bill.PharmacyId != attempt.PharmacyId || bill.BranchId != attempt.BranchId)
            return Forbid();
        if ((attempt.CashfreeLinkId == null && attempt.CashfreeOrderId == null) || attempt.GatewaySettingsId == null)
            return Conflict(new { message = "This is not a Cashfree payment attempt." });
        if (attempt.Status is "Captured" or "CANCELLED" or "TERMINATED" or "ExpiredConfirmed")
            return Ok(new { data = new { attempt.Status, paymentAttemptId = id, alreadyProcessed = true } });

        var (version, contextError) = await ResolveAttemptContextAsync(attempt, ct);
        if (version == null || contextError != null)
            return GatewayFailureResponse(attempt, contextError ?? new CashfreeGatewayException(
                CashfreeGatewayErrorCode.EnvironmentMismatch,
                "This payment attempt cannot be verified because its original merchant environment could not be determined.",
                409));
        return await ConfirmCashfreePayment(attempt, version, ct);
    }

    [HttpPost("gateway/verify")]
    public Task<IActionResult> Verify(PmsGatewayVerifyDto dto, CancellationToken ct) =>
        ReconcileAttempt(dto.PaymentAttemptId, ct);

    private async Task<IActionResult> ConfirmCashfreePayment(PharmacyGatewayAttempt attempt,
        BranchGatewaySettingsVersion version, CancellationToken ct, bool webhook = false)
    {
        bool isPaid;
        string status;
        try
        {
            using var client = _cashfree.Client(version);
            if (attempt.CashfreeOrderId is string orderId)
            {
                var order = await PmsCashfreeOrders.FindAsync(client, orderId, ct);
                if (order == null)
                {
                    if (!webhook)
                    {
                        var current = await _db.PharmacyGatewayAttempts.AsNoTracking()
                            .Where(x => x.Id == attempt.Id).Select(x => x.Status).SingleOrDefaultAsync(ct);
                        if (current == "Captured")
                            return Ok(new { data = new { status = "Captured", paymentAttemptId = attempt.Id, alreadyProcessed = true } });
                    }
                    return GatewayFailureResponse(attempt, new CashfreeGatewayException(
                        CashfreeGatewayErrorCode.ReferenceNotFound,
                        "Cashfree order was not found under the original merchant and environment.",
                        webhook ? 503 : 409), webhook);
                }
                if (!order.Matches(orderId, attempt.Amount))
                    return Conflict(new { message = "Cashfree reference, currency or amount mismatch." });
                status = order.Status;
                isPaid = status == "PAID";
            }
            else
            {
                var link = await PmsCashfreeSupport.FindLinkAsync(client, attempt.CashfreeLinkId!, ct);
                if (link == null)
                {
                    if (!webhook)
                    {
                        var current = await _db.PharmacyGatewayAttempts.AsNoTracking()
                            .Where(x => x.Id == attempt.Id).Select(x => x.Status).SingleOrDefaultAsync(ct);
                        if (current == "Captured")
                            return Ok(new { data = new { status = "Captured", paymentAttemptId = attempt.Id, alreadyProcessed = true } });
                    }
                    return GatewayFailureResponse(attempt, new CashfreeGatewayException(
                        CashfreeGatewayErrorCode.ReferenceNotFound,
                        "Cashfree link was not found under the original merchant and environment.",
                        webhook ? 503 : 409), webhook);
                }
                if (!link.Matches(attempt.CashfreeLinkId!, attempt.Amount))
                    return Conflict(new { message = "Cashfree reference, currency or amount mismatch." });
                status = link.Status;
                isPaid = link.IsPaid;
                if (!isPaid && (link.AmountPaid > 0 || status == "PAID"))
                {
                    await _db.PharmacyGatewayAttempts.Where(x => x.Id == attempt.Id && x.Status == "Pending")
                        .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "ReconciliationRequired"), ct);
                    return Conflict(new { message = "Cashfree reports a payment amount that requires manual reconciliation.",
                        paymentAttemptId = attempt.Id });
                }
            }
        }
        catch (Exception ex) when (IsGatewayError(ex))
        {
            var latestStatus = await _db.PharmacyGatewayAttempts.AsNoTracking()
                .Where(x => x.Id == attempt.Id).Select(x => x.Status).SingleOrDefaultAsync(ct);
            if (latestStatus == "Captured")
                return Ok(new { data = new { status = "Captured", paymentAttemptId = attempt.Id, alreadyProcessed = true } });
            var classified = PmsCashfreeSupport.ClassifyTransportException(ex, ct);
            return GatewayFailureResponse(attempt, classified, webhook);
        }
        if (!isPaid)
        {
            if (status is "EXPIRED" or "CANCELLED" or "TERMINATED" or "FAILED")
            {
                // Older direct QR attempts could be marked EXPIRED without a Cashfree confirmation.
                var terminalStatus = status == "EXPIRED" && attempt.CashfreeOrderId != null ? "ExpiredConfirmed" : status;
                await _db.PharmacyGatewayAttempts.Where(x => x.Id == attempt.Id &&
                        (x.Status == "Pending" || x.Status == "ReconciliationRequired" || (x.CashfreeOrderId != null && x.Status == "EXPIRED")))
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, terminalStatus), ct);
                return Ok(new { data = new { paymentAttemptId = attempt.Id, providerStatus = status } });
            }
            return StatusCode(webhook ? 503 : 200, new { data = new { paymentAttemptId = attempt.Id, providerStatus = status } });
        }
        return await ApplyCashfreePayment(attempt.Id, ct);
    }

    private async Task<IActionResult> ApplyCashfreePayment(int attemptId, CancellationToken ct)
    {
        var reference = await _db.PharmacyGatewayAttempts.AsNoTracking().FirstAsync(x => x.Id == attemptId, ct);
        var billReference = await _db.PharmacyBills.AsNoTracking().FirstAsync(x => x.Id == reference.BillId &&
            x.PharmacyId == reference.PharmacyId && x.BranchId == reference.BranchId, ct);
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var bill = await LockBill(billReference, ct);
        if (bill == null) return NotFound();
        var attempt = await _db.PharmacyGatewayAttempts.FirstAsync(x => x.Id == attemptId, ct);
        if (attempt.Status == "Captured")
            return Ok(new { data = new { status = "Captured", paymentAttemptId = attemptId, alreadyProcessed = true } });

        var paid = await NetPaid(bill);
        if (bill.PaymentStatus != "Paid" && paid >= bill.GrandTotal)
        {
            bill.PaymentStatus = "Paid";
            await _db.SaveChangesAsync(ct);
        }
        if (bill.PaymentStatus == "Cancelled" || attempt.Amount > bill.GrandTotal - paid)
        {
            attempt.Status = "ReconciliationRequired";
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Conflict(new { message = "Cashfree payment cannot be applied to this bill. Review it with the pharmacy merchant." });
        }

        _db.PharmacyPayments.Add(new PharmacyPayment
        {
            PharmacyId = attempt.PharmacyId, BranchId = attempt.BranchId, PharmacyBillId = attempt.BillId,
            PaymentMode = "Cashfree", TransactionId = attempt.CashfreeOrderId ?? attempt.CashfreeLinkId, PaidAmount = attempt.Amount,
            Status = "Paid", ReceivedByUserId = attempt.CreatedByUserId
        });
        attempt.Status = "Captured";
        var newPaid = paid + attempt.Amount;
        bill.PaymentStatus = newPaid >= bill.GrandTotal ? "Paid" : "PartiallyPaid";
        await _db.SaveChangesAsync(ct);
        await _invoiceService.TryFinalizeInTransactionAsync(bill, newPaid, attempt.CreatedByUserId, ct);
        await tx.CommitAsync(ct);
        try { await _realtime.PublishReportsChangedAsync(bill.PharmacyId, bill.BranchId, new[] { "sales", "payments" }, ct); } catch { }
        return Ok(new { data = new { status = attempt.Status, paymentAttemptId = attempt.Id,
            billId = bill.Id, paidAmount = attempt.Amount, balanceDue = Math.Max(0, bill.GrandTotal - paid - attempt.Amount) } });
    }

    [AllowAnonymous]
    [HttpPost("gateway/webhook/{merchantKey}")]
    [RequestSizeLimit(256_000)]
    public async Task<IActionResult> Webhook(string merchantKey, CancellationToken ct)
    {
        var merchant = await _db.BranchGatewaySettings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.WebhookRoutingKey == merchantKey && x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId, ct);
        if (merchant == null || string.IsNullOrWhiteSpace(merchant.EncryptedKeySecret))
            return NotFound();

        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, ct);
        var raw = body.ToArray();
        string? reference;
        try
        {
            using var json = JsonDocument.Parse(raw);
            reference = PmsCashfreeOrders.ReadOrderWebhookReference(json.RootElement)
                ?? PmsCashfreeSupport.ReadLinkEventReference(raw);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { return BadRequest(); }

        if (reference == null || !(reference.StartsWith("cfbill-", StringComparison.Ordinal) ||
            reference.StartsWith("pmsqr-", StringComparison.Ordinal)))
        {
            // Still authenticate unknown/non-matching events against active merchant secret.
            try
            {
                if (!PmsCashfreeSupport.VerifyWebhook(raw, Request.Headers["x-webhook-timestamp"].ToString(),
                    Request.Headers["x-webhook-signature"].ToString(), _cashfree.Decrypt(string.IsNullOrEmpty(merchant.EncryptedWebhookSecret)
                        ? merchant.EncryptedKeySecret : merchant.EncryptedWebhookSecret)))
                    return Unauthorized();
            }
            catch (Exception ex) when (IsGatewayError(ex)) { return StatusCode(503); }
            return Ok();
        }

        var attempt = await _db.PharmacyGatewayAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.GatewaySettingsId == merchant.Id && x.PharmacyId == merchant.PharmacyId &&
            (x.CashfreeLinkId == reference || x.CashfreeOrderId == reference), ct);
        if (attempt == null)
            return StatusCode(503);

        var (version, contextError) = await ResolveAttemptContextAsync(attempt, ct);
        if (version == null || contextError != null)
            return StatusCode(409, new { code = contextError?.Code ?? CashfreeGatewayErrorCode.EnvironmentMismatch, traceId = HttpContext.TraceIdentifier });

        try
        {
            var encryptedWebhook = string.IsNullOrEmpty(version.EncryptedWebhookSecret)
                ? version.EncryptedKeySecret : version.EncryptedWebhookSecret;
            if (!PmsCashfreeSupport.VerifyWebhook(raw, Request.Headers["x-webhook-timestamp"].ToString(),
                Request.Headers["x-webhook-signature"].ToString(), _cashfree.Decrypt(encryptedWebhook)))
                return Unauthorized();
        }
        catch (Exception ex) when (IsGatewayError(ex))
        { return StatusCode(503); }

        if (attempt.Status is "Captured" or "CANCELLED" or "TERMINATED" or "ExpiredConfirmed")
            return Ok();
        return await ConfirmCashfreePayment(attempt, version, ct, webhook: true);
    }

    private async Task<(BranchGatewaySettingsVersion? Version, CashfreeGatewayException? Error)> ResolveAttemptContextAsync(
        PharmacyGatewayAttempt attempt,
        CancellationToken ct)
    {
        if (attempt.GatewaySettingsVersionId.HasValue)
        {
            var version = await _db.BranchGatewaySettingsVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == attempt.GatewaySettingsVersionId.Value &&
                    x.PharmacyId == attempt.PharmacyId, ct);
            if (version == null)
                return (null, new CashfreeGatewayException(
                    CashfreeGatewayErrorCode.EnvironmentMismatch,
                    "The original Cashfree credential version for this attempt is unavailable.",
                    409));

            if (!string.IsNullOrWhiteSpace(attempt.GatewayEnvironment) &&
                !string.Equals(version.Environment, attempt.GatewayEnvironment, StringComparison.Ordinal))
                return (null, new CashfreeGatewayException(
                    CashfreeGatewayErrorCode.EnvironmentMismatch,
                    "This payment attempt's environment does not match its credential version.",
                    409));

            return (version, null);
        }

        if (string.IsNullOrWhiteSpace(attempt.GatewayEnvironment))
            return (null, new CashfreeGatewayException(
                CashfreeGatewayErrorCode.EnvironmentMismatch,
                "This legacy payment attempt has ambiguous environment provenance and requires administrator reconciliation against original Cashfree records.",
                409));

        var merchant = await _db.BranchGatewaySettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == attempt.GatewaySettingsId && x.PharmacyId == attempt.PharmacyId &&
                x.BranchId == PmsCashfreeSupport.SharedMerchantBranchId, ct);
        if (merchant == null)
            return (null, new CashfreeGatewayException(
                CashfreeGatewayErrorCode.EnvironmentMismatch,
                "The pharmacy Cashfree merchant is unavailable.",
                409));

        if (!string.Equals(merchant.Environment, attempt.GatewayEnvironment, StringComparison.Ordinal))
            return (null, new CashfreeGatewayException(
                CashfreeGatewayErrorCode.EnvironmentMismatch,
                $"This payment attempt was created under {attempt.GatewayEnvironment}, but the merchant is currently configured for {merchant.Environment}.",
                409));

        return (new BranchGatewaySettingsVersion
        {
            Id = merchant.ActiveVersionId ?? 0,
            GatewaySettingsId = merchant.Id,
            PharmacyId = merchant.PharmacyId,
            Environment = merchant.Environment,
            KeyId = merchant.KeyId,
            EncryptedKeySecret = merchant.EncryptedKeySecret,
            EncryptedWebhookSecret = merchant.EncryptedWebhookSecret,
            MerchantIdentityFingerprint = PmsCashfreeSupport.MerchantFingerprint(merchant.Environment, merchant.KeyId),
            IsVerified = merchant.IsVerified,
            VerifiedAt = merchant.VerifiedAt,
            IsActive = true,
            CreatedAt = merchant.UpdatedAt
        }, null);
    }

    private IActionResult GatewayFailureResponse(PharmacyGatewayAttempt attempt, CashfreeGatewayException ex, bool webhook = false)
    {
        var traceId = HttpContext.TraceIdentifier;
        _logger.LogWarning(
            "Cashfree gateway verification failed TraceId={TraceId} AttemptId={AttemptId} BillId={BillId} Code={Code} UpstreamStatus={UpstreamStatus} ProviderErrorCode={ProviderErrorCode} UpstreamRequestId={UpstreamRequestId} Environment={Environment}",
            traceId, attempt.Id, attempt.BillId, ex.Code, ex.UpstreamStatusCode, ex.ProviderErrorCode, ex.UpstreamRequestId, attempt.GatewayEnvironment ?? "Unknown");

        var statusCode = webhook ? (ex.HttpStatus >= 500 ? ex.HttpStatus : 503) : ex.HttpStatus;
        return StatusCode(statusCode, new
        {
            success = false,
            code = ex.Code,
            message = ex.Message,
            paymentAttemptId = attempt.Id,
            billId = attempt.BillId,
            attemptStatus = attempt.Status,
            attemptEnvironment = attempt.GatewayEnvironment,
            requiresReconciliation = true,
            traceId
        });
    }

    private static bool IsGatewayError(Exception ex) =>
        ex is CashfreeGatewayException or HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException
            or FormatException or CryptographicException or KeyNotFoundException;

    [HttpPost("manual")]
    public Task<IActionResult> Cash([FromBody] PmsCashDto dto, CancellationToken ct) =>
        RecordCash(dto, ct);

    [HttpPost("/api/pharmacy/operations/bills/{billId:int}/split-payment")]
    public async Task<IActionResult> SplitPayment(int billId, [FromBody] SplitPaymentRequest dto,
        [FromServices] IPharmacyRealtimeNotifier realtime, CancellationToken ct)
    {
        if (dto.Parts == null || dto.Parts.Count is < 1 or > 50 ||
            dto.Parts.Any(part => part == null || part.Amount <= 0 ||
                part.Amount > 9999999999999999.99m || decimal.Round(part.Amount, 2) != part.Amount))
            return BadRequest(new { message = "Provide 1–50 positive cash amounts with up to two decimal places." });

        if (dto.Parts.Any(part => !string.Equals(part.Mode?.Trim(), "Cash", StringComparison.OrdinalIgnoreCase)))
            return BadRequest(new { message = "Record cash with the manual payment API and collect online payments through the Cashfree gateway." });

        return await RecordCash(new PmsCashDto
        {
            BillId = billId,
            Amount = dto.Parts.Sum(part => part.Amount),
            IdempotencyKey = dto.IdempotencyKey ?? ""
        }, ct, realtime);
    }

    private async Task<IActionResult> RecordCash(PmsCashDto dto, CancellationToken ct, IPharmacyRealtimeNotifier? realtime = null)
    {
        var (bill, user, error) = await BillAccess(dto.BillId, "Create");
        if (error != null) return StatusCode(error == "Bill not found." ? 404 : 403, new { message = error });
        var idempotencyKey = dto.IdempotencyKey?.Trim();
        if (string.IsNullOrEmpty(idempotencyKey) || idempotencyKey.Length > 100) return BadRequest(new { message = "idempotencyKey required." });
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        bill = await LockBill(bill!, ct);
        if (bill == null) return NotFound();
        var existing = await _db.PharmacyGatewayAttempts.FirstOrDefaultAsync(x =>
            x.PharmacyId == bill.PharmacyId && x.BranchId == bill.BranchId && x.IdempotencyKey == idempotencyKey, ct);
        if (existing != null)
        {
            if (existing.BillId != dto.BillId || existing.Amount != dto.Amount || existing.Method != "cash") return Conflict(new { message = "Idempotency key reused." });
            if (realtime != null)
                return Ok(new { success = true, bill.PaymentStatus,
                    outstanding = Math.Max(0m, bill.GrandTotal - await NetPaid(bill)), alreadyProcessed = true });
            return Ok(new { data = new { paymentAttemptId = existing.Id, existing.Status, alreadyProcessed = true } });
        }
        var sharedSettings = await Settings(bill);
        var settings = await OfflineSettings(bill, sharedSettings);
        if (settings != null && !settings.CashEnabled)
            return Conflict(new { success = false, code = "CASH_DISABLED_FOR_BRANCH", message = "Cash is not enabled for this branch." });

        if (bill.PaymentStatus == "Cancelled")
            return BadRequest(new { success = false, message = "A cancelled bill cannot accept payments." });
        if (dto.Amount <= 0 || decimal.Round(dto.Amount, 2) != dto.Amount)
            return BadRequest(new { success = false, message = "Amount must be positive INR with up to 2 decimal places." });

        var blockingAttempt = await ReconcileBlockingAttemptAsync(bill, sharedSettings, ct);
        var paid = await NetPaid(bill);
        if (bill.PaymentStatus != "Paid" && paid >= bill.GrandTotal)
        {
            bill.PaymentStatus = "Paid";
            await _db.SaveChangesAsync(ct);
        }
        var outstandingAmount = Math.Round(Math.Max(0m, bill.GrandTotal - paid), 2);
        var reservedAmount = Math.Round(await ActiveReservedAmountAsync(bill, ct), 2);
        var availableAmount = Math.Round(Math.Max(0m, outstandingAmount - reservedAmount), 2);

        if (outstandingAmount <= 0m || bill.PaymentStatus == "Paid")
        {
            return Conflict(new
            {
                success = false,
                code = "BILL_ALREADY_PAID",
                message = "This bill is already fully paid.",
                billId = bill.Id,
                requestedAmount = dto.Amount,
                outstandingAmount,
                availableAmount = 0m
            });
        }

        if (blockingAttempt != null)
            return AttemptConflict(blockingAttempt, dto.Amount, outstandingAmount, reservedAmount);

        if (dto.Amount > availableAmount)
        {
            return Conflict(new
            {
                success = false,
                code = "INSUFFICIENT_AVAILABLE_BALANCE",
                message = "Payment amount exceeds available balance.",
                billId = bill.Id,
                requestedAmount = dto.Amount,
                outstandingAmount,
                reservedAmount,
                availableAmount
            });
        }

        if (settings != null && !settings.PartialPaymentsEnabled && dto.Amount != outstandingAmount)
            return BadRequest(new { success = false, message = "Partial payments are disabled for this branch." });
        var attempt = new PharmacyGatewayAttempt { PharmacyId = bill!.PharmacyId, BranchId = bill.BranchId,
            BillId = bill.Id, CreatedByUserId = user, IdempotencyKey = idempotencyKey, Amount = dto.Amount, Method = "cash", Status = "Captured" };
        _db.PharmacyGatewayAttempts.Add(attempt);
        _db.PharmacyPayments.Add(new PharmacyPayment { PharmacyId = bill.PharmacyId, BranchId = bill.BranchId, PharmacyBillId = bill.Id,
            PaymentMode = "Cash", TransactionId = $"PMS-CASH-{Guid.NewGuid():N}", PaidAmount = dto.Amount,
            Status = "Paid", ReceivedByUserId = user,
            Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim() });
        var newPaid = paid + dto.Amount;
        bill.PaymentStatus = newPaid >= bill.GrandTotal ? "Paid" : "PartiallyPaid";
        await _db.SaveChangesAsync(ct);
        await _invoiceService.TryFinalizeInTransactionAsync(bill, newPaid, user, ct);
        await tx.CommitAsync(ct);
        try { await _realtime.PublishReportsChangedAsync(bill.PharmacyId, bill.BranchId, new[] { "sales", "payments" }, ct); } catch { }
        if (realtime != null)
        {
            await realtime.PublishAsync(bill.PharmacyId, bill.BranchId, "BillPaymentUpdated", new { BillId = bill.Id, bill.PaymentStatus });
            return Ok(new { success = true, bill.PaymentStatus, outstanding = Math.Max(0m, bill.GrandTotal - paid - dto.Amount) });
        }
        return StatusCode(201, new { data = new { paymentAttemptId = attempt.Id, billId = bill.Id, paidAmount = dto.Amount,
            totalPaid = paid + dto.Amount, balanceDue = Math.Max(0, bill.GrandTotal - paid - dto.Amount), billStatus = bill.PaymentStatus } });
    }

    [HttpPost("bank-transfers")]
    public async Task<IActionResult> BankTransfer([FromBody] PmsBankTransferDto dto)
    {
        var (bill, user, error) = await BillAccess(dto.BillId, "Create");
        if (error != null) return StatusCode(error == "Bill not found." ? 404 : 403, new { message = error });
        var settings = await OfflineSettings(bill!, await Settings(bill!));
        if (settings?.BankEnabled != true) return Conflict(new { message = "Bank transfer is not enabled for this branch." });
        if (string.IsNullOrWhiteSpace(dto.Utr) || dto.Utr.Length > 100 || string.IsNullOrWhiteSpace(dto.BankName))
            return BadRequest(new { message = "UTR and bank name required." });
        var check = await ValidateAmount(bill!, settings, dto.Amount);
        if (check != null) return BadRequest(new { message = check });
        if (await _db.PharmacyBankTransferRequests.AnyAsync(x => x.PharmacyId == bill!.PharmacyId && x.BranchId == bill.BranchId && x.Utr == dto.Utr.Trim()))
            return Conflict(new { message = "UTR already submitted for this branch." });
        var request = new PharmacyBankTransferRequest { PharmacyId = bill!.PharmacyId, BranchId = bill.BranchId,
            BillId = bill.Id, Amount = dto.Amount, Utr = dto.Utr.Trim(), BankName = dto.BankName.Trim(), SubmittedByUserId = user };
        _db.PharmacyBankTransferRequests.Add(request); await _db.SaveChangesAsync();
        return StatusCode(201, new { data = new { transferId = request.Id, request.Status, amount = request.Amount,
            note = "Payment is not credited until bank receipt is independently verified." } });
    }

    [HttpGet("bank-transfers")]
    [Authorize(Roles = "PharmacyAdmin")]
    public async Task<IActionResult> ListBankTransfers(int branchId, int page = 1, int pageSize = 25,
        CancellationToken ct = default)
    {
        var scope = await _access.ResolveAsync(User, branchId);
        if (scope.Error != null || !await _access.CanAsync(scope.User, "Bills", "View")) return Forbid();
        if (page is < 1 or > 100_000 || pageSize is < 1 or > 100)
            return BadRequest(new { message = "Supply a valid page and a page size from 1 to 100." });
        var query = _db.PharmacyBankTransferRequests.AsNoTracking().Where(x =>
            x.PharmacyId == scope.Pharmacy && x.BranchId == scope.Branch && x.Status == "PendingVerification");
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new { transferId = x.Id, x.BillId, x.Amount, x.Utr, x.BankName, x.Status, x.CreatedAt })
            .ToListAsync(ct);
        return Ok(new { data = new { branchId, page, pageSize, total, items } });
    }

    [HttpPost("bank-transfers/{id:int}/confirm")]
    [Authorize(Roles = "PharmacyAdmin")]
    public async Task<IActionResult> ConfirmBank(int id, [FromBody] PmsBankConfirmDto dto, CancellationToken ct)
    {
        var request = await _db.PharmacyBankTransferRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (request == null) return NotFound();
        var (bill, user, error) = await BillAccess(request.BillId, "Edit");
        if (error != null || bill!.PharmacyId != request.PharmacyId || bill.BranchId != request.BranchId) return Forbid();
        if (dto.Decision is not ("Confirm" or "Reject")) return BadRequest(new { message = "Decision must be Confirm or Reject." });
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        bill = await LockBill(bill!, ct);
        if (bill == null) return NotFound();
        var tracked = await _db.PharmacyBankTransferRequests.FirstAsync(x => x.Id == id);
        if (tracked.Status != "PendingVerification") return Conflict(new { message = "Transfer has already been reviewed." });
        if (dto.Decision == "Reject")
        { tracked.Status = "Rejected"; tracked.VerifiedByUserId = user; tracked.VerifiedAt = DateTime.UtcNow;
          await _db.SaveChangesAsync(); await tx.CommitAsync(); return Ok(new { data = new { transferId = id, status = "Rejected" } }); }
        var blockingAttempt = await BlockingAttempt(bill, ct);
        if (blockingAttempt != null) return AttemptConflict(blockingAttempt);
        var paid = await NetPaid(bill);
        if (tracked.Amount > bill.GrandTotal - paid) return Conflict(new { message = "Transfer exceeds outstanding balance. Reconcile before confirming." });
        _db.PharmacyPayments.Add(new PharmacyPayment { PharmacyId = bill.PharmacyId, BranchId = bill.BranchId, PharmacyBillId = bill.Id,
            PaymentMode = "BankTransfer", TransactionId = tracked.Utr, PaidAmount = tracked.Amount, Status = "Paid", ReceivedByUserId = user });
        tracked.Status = "Verified"; tracked.VerifiedByUserId = user; tracked.VerifiedAt = DateTime.UtcNow;
        var newPaid = paid + tracked.Amount;
        bill.PaymentStatus = newPaid >= bill.GrandTotal ? "Paid" : "PartiallyPaid";
        await _db.SaveChangesAsync(ct);
        await _invoiceService.TryFinalizeInTransactionAsync(bill, newPaid, user, ct);
        await tx.CommitAsync(ct);
        return Ok(new { data = new { transferId = id, status = "Verified", billStatus = bill.PaymentStatus } });
    }

    [HttpPost("bills/{billId:int}/complete-zero-value")]
    public async Task<IActionResult> CompleteZeroValueBill(int billId, CancellationToken ct)
    {
        var (bill, user, error) = await BillAccess(billId, "Create");
        if (error != null) return StatusCode(error == "Bill not found." ? 404 : 403, new { message = error });

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        bill = await LockBill(bill!, ct);
        if (bill == null) return NotFound();
        if (bill.PaymentStatus == "Cancelled")
            return BadRequest(new { message = "A cancelled bill cannot be finalized." });
        if (bill.GrandTotal > 0m)
            return Conflict(new { message = "Only zero-value bills can use zero-value completion." });

        bill.PaymentStatus = "Paid";
        await _db.SaveChangesAsync(ct);
        var snapshot = await _invoiceService.TryFinalizeInTransactionAsync(bill, 0m, user, ct);
        await tx.CommitAsync(ct);

        return Ok(new { data = new { billId = bill.Id, status = "Paid", invoiceNumber = snapshot?.InvoiceNumber } });
    }

    [HttpGet("transactions")]
    public async Task<IActionResult> Transactions([FromQuery] int? branchId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var a = await _access.ResolveAsync(User, branchId);
        if (a.Error != null) return StatusCode(403, new { message = a.Error });
        if (!await _access.CanAsync(a.User, "Bills", "View")) return Forbid();
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
        var query = _db.PharmacyPayments.AsNoTracking().Where(x => x.PharmacyId == a.Pharmacy && x.BranchId == a.Branch);
        var total = await query.CountAsync();
        var items = await query.OrderByDescending(x => x.PaymentDate).Skip((page-1)*pageSize).Take(pageSize)
            .Select(x => new { paymentId = x.Id, billId = x.PharmacyBillId, x.PaymentMode, x.PaidAmount,
                x.RefundedAmount, x.Status, x.TransactionId, x.PaymentDate }).ToListAsync();
        return Ok(new { data = new { items, total, hasMore = (long)page * pageSize < total } });
    }

    [HttpGet("transactions/export")]
    [HttpGet("gateway/export-excel")]
    public async Task<IActionResult> Export([FromQuery] int? branchId)
    {
        var a = await _access.ResolveAsync(User, branchId);
        if (a.Error != null) return StatusCode(403, new { message = a.Error });
        if (!await _access.CanAsync(a.User, "Reports", "View")) return Forbid();
        var rows = await (from payment in _db.PharmacyPayments.AsNoTracking()
            join bill in _db.PharmacyBills.AsNoTracking() on payment.PharmacyBillId equals bill.Id
            join patient in _db.Patients.AsNoTracking() on bill.PatientId equals patient.Id
            where payment.PharmacyId == a.Pharmacy && payment.BranchId == a.Branch &&
                bill.PharmacyId == a.Pharmacy && bill.BranchId == a.Branch
            orderby payment.PaymentDate descending
            select new { payment.Id, payment.PharmacyBillId, payment.PaymentDate, payment.PaymentMode,
                payment.TransactionId, payment.PaidAmount, payment.RefundedAmount, payment.Status,
                bill.GrandTotal, PatientName = patient.Name, PatientPhone = patient.Phone }).Take(10000).ToListAsync();
        var sb = new StringBuilder("PaymentId,BillId,DateIST,Patient,Phone,InvoiceTotal,PaidAmount,RefundedAmount,Method,Reference,Status\r\n");
        foreach (var x in rows)
        {
            var ist = x.PaymentDate.AddHours(5).AddMinutes(30); // Stored timestamps are UTC.
            sb.AppendLine(string.Join(",", new[] { x.Id.ToString(), x.PharmacyBillId.ToString(), Csv(ist.ToString("yyyy-MM-dd HH:mm:ss")),
                Csv(x.PatientName), Csv(x.PatientPhone), x.GrandTotal.ToString(System.Globalization.CultureInfo.InvariantCulture),
                x.PaidAmount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                x.RefundedAmount.ToString(System.Globalization.CultureInfo.InvariantCulture), Csv(x.PaymentMode),
                Csv(x.TransactionId), Csv(x.Status) }));
        }
        return File(new UTF8Encoding(true).GetBytes(sb.ToString()), "text/csv", "pms-payments.csv");
    }
    private static string Csv(string? value)
    {
        var s = value ?? "";
        if (s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    [HttpPost("gateway/simulate-qr-payment/{billId:int}")]
    public IActionResult Simulate(int billId) => _environment.IsDevelopment()
        ? Ok(new { simulated = true, billId, credited = false, message = "Development simulation only; no real payment or bill credit." })
        : NotFound();

    private async Task<string?> ValidateAmount(PharmacyBill bill, BranchGatewaySettings? settings, decimal amount)
    {
        if (bill.PaymentStatus == "Cancelled") return "A cancelled bill cannot accept payments.";
        if (amount <= 0 || decimal.Round(amount, 2) != amount) return "Amount must be positive INR with up to 2 decimal places.";
        var outstanding = bill.GrandTotal - await NetPaid(bill);
        if (outstanding <= 0 || amount > outstanding) return "Payment exceeds the outstanding bill balance.";
        if (settings != null && !settings.PartialPaymentsEnabled && amount != outstanding) return "Partial payments are disabled for this branch.";
        return null;
    }
}
