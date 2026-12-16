using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using AuthDemo.Data;
using AuthDemo.Models;
using AuthDemo.Services;
using AuthDemo.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Controllers;

[ApiController]
[Authorize(Roles = "PharmacySuperAdmin")]
[Route("api/pharmacy-super-admin/subscription-requests")]
public sealed class PharmacySubscriptionRequestsController(
    AppDbContext db, IConfiguration configuration, IEmailService email, PharmacySubscriptionCashfree gateway,
    PharmacySubscriptionProvisioningService provisioning,
    ILogger<PharmacySubscriptionRequestsController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct, int page = 1, int pageSize = 20)
    {
        if (!await IsActiveSuperAdminAsync(ct))
            return Forbid();

        page = Math.Clamp(page, 1, 1_000_000);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.PharmacySubscriptionRequests.AsNoTracking();
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.Id,
                x.PlanId,
                x.PlanName,
                x.QuotedAmountPaise,
                QuotedAmountInr = x.QuotedAmountPaise / 100m,
                PaidAmountPaise = x.PaidAmountPaise,
                PaidAmountInr = x.PaidAmountPaise.HasValue ? x.PaidAmountPaise.Value / 100m : (decimal?)null,
                Currency = x.PaymentCurrency ?? "INR",
                x.BillingIntervalMonths,
                BillingCycle = x.BillingIntervalMonths == 12 ? "annual" : "monthly",
                x.BranchLimit,
                x.FullName,
                x.PharmacyName,
                x.Email,
                x.Phone,
                x.City,
                x.BranchCount,
                x.Status,
                CreatedAt = DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc),
                PaidAt = x.PaidAt.HasValue ? DateTime.SpecifyKind(x.PaidAt.Value, DateTimeKind.Utc) : (DateTime?)null,
                x.PaymentReference,
                OrderId = x.PaymentReference,
                x.GatewayPaymentId,
                x.PaymentMethod,
                x.PaymentProvider,
                x.PaymentEnvironment,
                PaymentStatus = x.ProviderPaymentStatus ?? (x.Status == "Paid" ? "Captured" : x.Status),
                x.ReconciliationStatus,
                Payment = new
                {
                    Provider = x.PaymentProvider,
                    Environment = x.PaymentEnvironment,
                    OrderId = x.PaymentReference,
                    PaymentId = x.GatewayPaymentId,
                    Method = x.PaymentMethod,
                    Status = x.ProviderPaymentStatus ?? (x.Status == "Paid" ? "Captured" : x.Status),
                    AmountPaise = x.PaidAmountPaise,
                    AmountInr = x.PaidAmountPaise.HasValue ? x.PaidAmountPaise.Value / 100m : (decimal?)null,
                    Currency = x.PaymentCurrency ?? "INR",
                    PaidAt = x.PaidAt.HasValue ? DateTime.SpecifyKind(x.PaidAt.Value, DateTimeKind.Utc) : (DateTime?)null,
                    x.ReconciliationStatus
                },
                x.PharmacyId,
                x.AdminId,
                x.ActivatedAt,
                x.ExpiresAt
            })
            .ToListAsync(ct);
        return Ok(new { items, total, page, pageSize });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        if (!await IsActiveSuperAdminAsync(ct))
            return Forbid();

        var request = await db.PharmacySubscriptionRequests.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new
            {
                x.Id,
                x.PlanId,
                x.PlanName,
                x.QuotedAmountPaise,
                QuotedAmountInr = x.QuotedAmountPaise / 100m,
                PaidAmountPaise = x.PaidAmountPaise,
                PaidAmountInr = x.PaidAmountPaise.HasValue ? x.PaidAmountPaise.Value / 100m : (decimal?)null,
                Currency = x.PaymentCurrency ?? "INR",
                x.BillingIntervalMonths,
                BillingCycle = x.BillingIntervalMonths == 12 ? "annual" : "monthly",
                x.BranchLimit,
                x.FullName,
                x.PharmacyName,
                x.Email,
                x.Phone,
                x.City,
                x.BranchCount,
                x.Message,
                x.Status,
                CreatedAt = DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc),
                x.ReviewedAt,
                x.ReviewedByUserId,
                x.AdminId,
                x.PharmacyId,
                x.ActivatedAt,
                x.ExpiresAt,
                x.InvitationExpiresAt,
                PaidAt = x.PaidAt.HasValue ? DateTime.SpecifyKind(x.PaidAt.Value, DateTimeKind.Utc) : (DateTime?)null,
                x.PaymentReference,
                OrderId = x.PaymentReference,
                x.GatewayPaymentId,
                x.PaymentMethod,
                x.PaymentProvider,
                x.PaymentEnvironment,
                PaymentStatus = x.ProviderPaymentStatus ?? (x.Status == "Paid" ? "Captured" : x.Status),
                x.ReconciliationStatus,
                Payment = new
                {
                    Provider = x.PaymentProvider,
                    Environment = x.PaymentEnvironment,
                    OrderId = x.PaymentReference,
                    PaymentId = x.GatewayPaymentId,
                    Method = x.PaymentMethod,
                    Status = x.ProviderPaymentStatus ?? (x.Status == "Paid" ? "Captured" : x.Status),
                    AmountPaise = x.PaidAmountPaise,
                    AmountInr = x.PaidAmountPaise.HasValue ? x.PaidAmountPaise.Value / 100m : (decimal?)null,
                    Currency = x.PaymentCurrency ?? "INR",
                    PaidAt = x.PaidAt.HasValue ? DateTime.SpecifyKind(x.PaidAt.Value, DateTimeKind.Utc) : (DateTime?)null,
                    x.ReconciliationStatus
                },
                paymentRequired = x.Status == "Pending" || x.PaymentReference != null
            }).SingleOrDefaultAsync(ct);
        return request is null ? NotFound() : Ok(request);
    }

    [HttpPost("backfill-purchase-events")]
    public async Task<IActionResult> BackfillPurchaseEvents(CancellationToken ct, int batchSize = 50)
    {
        if (!await IsActiveSuperAdminAsync(ct))
            return Forbid();

        batchSize = Math.Clamp(batchSize, 1, 200);
        var paidIdsWithOutbox = db.SubscriptionPurchaseEventOutboxes.AsNoTracking()
            .Where(o => o.EventType == "SubscriptionPurchased")
            .Select(o => o.SubscriptionRequestId);

        var candidates = await db.PharmacySubscriptionRequests.AsNoTracking()
            .Where(r => r.Status == "Paid" && !paidIdsWithOutbox.Contains(r.Id))
            .OrderBy(r => r.Id)
            .Take(batchSize)
            .ToListAsync(ct);

        int backfilled = 0;
        int skippedUnverified = 0;

        foreach (var req in candidates)
        {
            ConfirmedPaymentSnapshot? snapshot = null;
            if (!string.IsNullOrWhiteSpace(req.PaymentReference) &&
                req.PaymentReference.StartsWith(PharmacySubscriptionCashfree.ReferencePrefix, StringComparison.Ordinal))
            {
                try
                {
                    var verified = await gateway.FindOrderWithPaymentAsync(req, ct);
                    if (verified.Order is null ||
                        !verified.Order.Matches(req.PaymentReference, req.QuotedAmountPaise / 100m) ||
                        !string.Equals(verified.Order.Status, "PAID", StringComparison.OrdinalIgnoreCase))
                    {
                        skippedUnverified++;
                        continue;
                    }

                    snapshot = verified.Snapshot is not null
                        ? verified.Snapshot with { ReconciliationStatus = "Backfilled" }
                        : null;
                }
                catch
                {
                    skippedUnverified++;
                    continue;
                }
            }
            else if (req.PaidAt.HasValue)
            {
                snapshot = new ConfirmedPaymentSnapshot(
                    ConfirmedPaymentId: req.GatewayPaymentId ?? req.PaymentReference ?? $"hist-{req.Id}",
                    PaidAmountPaise: req.PaidAmountPaise ?? req.QuotedAmountPaise,
                    Currency: req.PaymentCurrency ?? "INR",
                    PaymentMethod: req.PaymentMethod,
                    Provider: req.PaymentProvider ?? "Cashfree",
                    Environment: req.PaymentEnvironment ?? "sandbox",
                    PaidAt: req.PaidAt.Value,
                    ReconciliationStatus: "Backfilled");
            }
            else
            {
                skippedUnverified++;
                continue;
            }

            await provisioning.EnsurePurchaseEventForPaidRequestAsync(req.Id, snapshot, true, ct);
            backfilled++;
        }

        return Ok(new { processed = candidates.Count, backfilled, skippedUnverified });
    }

    private async Task<bool> IsActiveSuperAdminAsync(CancellationToken ct) =>
        int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) &&
        await db.Users.AsNoTracking().AnyAsync(u =>
            u.Id == userId && u.IsActive && u.AccountStatus == "Active" && u.Role == "PharmacySuperAdmin", ct);

    [HttpPost("{id:int}/approve")]
    public Task<IActionResult> Approve(int id, CancellationToken ct) => SendPaymentLink(id, ct);

    [HttpPost("{id:int}/resend-invitation")]
    public async Task<IActionResult> Resend(int id, CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var reviewerId))
            return Unauthorized();

        var request = await db.PharmacySubscriptionRequests.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        if (request is null)
            return NotFound();
        if (request.Status is not ("Paid" or "Approved") || request.AdminId.HasValue ||
            (request.PaymentReference != null && request.PaidAt == null))
            return Conflict(new { message = "This request is not ready for an invitation." });

        return await Invite(request, reviewerId, ct);
    }

    [HttpPost("{id:int}/reject")]
    public async Task<IActionResult> Reject(int id, CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var reviewerId))
            return Unauthorized();

        var now = DateTime.UtcNow;
        var changed = await db.PharmacySubscriptionRequests
            .Where(x => x.Id == id && x.Status == "Pending")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "Rejected")
                .SetProperty(x => x.ReviewedByUserId, (int?)reviewerId)
                .SetProperty(x => x.ReviewedAt, (DateTime?)now), ct);
        if (changed == 0)
            return await StateConflict(id, ct);
        return NoContent();
    }

    private async Task<IActionResult> Invite(PharmacySubscriptionRequest request, int reviewerId, CancellationToken ct)
    {
        var id = request.Id;
        var expectedStatus = request.Status;
        if (await db.Users.AnyAsync(x => x.Email != null && x.Email.ToLower() == request.Email, ct))
            return Conflict(new { message = "This email already has an account. Invitations are for new accounts." });

        if (!TryInvitePage(out var page))
            return StatusCode(503, new { message = "Configure PharmacyFrontend:SubscriptionInviteUrl first." });

        var bytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToHexString(bytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var now = DateTime.UtcNow;
        var expiry = now.AddHours(24);
        var reviewedAt = request.ReviewedAt ?? now;
        var reviewedBy = request.ReviewedByUserId ?? reviewerId;
        var changed = await db.PharmacySubscriptionRequests
            .Where(x => x.Id == id && x.Status == expectedStatus && x.AdminId == null &&
                x.InvitationHash == request.InvitationHash)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "Approved")
                .SetProperty(x => x.ReviewedAt, (DateTime?)reviewedAt)
                .SetProperty(x => x.ReviewedByUserId, (int?)reviewedBy)
                .SetProperty(x => x.InvitationHash, hash)
                .SetProperty(x => x.InvitationExpiresAt, (DateTime?)expiry), ct);
        if (changed == 0)
            return await StateConflict(id, ct);

        // Use a fragment so the browser does not send the invitation token to the web server.
        var inviteUrl = new UriBuilder(page!) { Fragment = $"token={token}" }.Uri.AbsoluteUri;
        try
        {
            await email.SendPharmacySubscriptionInvitationAsync(request.Email, request.FullName, inviteUrl);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Invitation email failed for subscription request {RequestId}", id);
            return Ok(new { id, status = "Approved", emailSent = false,
                message = "The request was approved. Use resend-invitation to retry email delivery." });
        }

        return Ok(new { id, status = "Approved", emailSent = true, invitationExpiresAt = expiry });
    }

    [HttpPost("{id:int}/reconcile-payment")]
    public async Task<IActionResult> ReconcilePayment(int id, CancellationToken ct)
    {
        var request = await db.PharmacySubscriptionRequests.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        if (request is null)
            return NotFound();

        return await ConfirmPayment(request, ct);
    }

    [AllowAnonymous]
    [RequestSizeLimit(65536)]
    [HttpPost(PharmacySubscriptionCashfree.WebhookPath)]
    public async Task<IActionResult> PaymentWebhook(CancellationToken ct)
    {
        var correlationId = HttpContext.TraceIdentifier;
        var timestamp = Request.Headers["x-webhook-timestamp"].ToString();
        var signature = Request.Headers["x-webhook-signature"].ToString();

        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, ct);
        var raw = body.ToArray();

        string? eventType = null;
        string? orderId = null;
        string? linkReference = null;
        try
        {
            using var json = JsonDocument.Parse(raw);
            var root = json.RootElement;
            eventType = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (eventType == "PAYMENT_SUCCESS_WEBHOOK")
                orderId = PmsCashfreeOrders.ReadSuccessfulOrderEvent(root);
            else if (eventType == "PAYMENT_LINK_EVENT")
                linkReference = PmsCashfreeSupport.ReadPaidLinkEvent(raw);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            logger.LogWarning("Rejected malformed subscription webhook CorrelationId={CorrelationId}", correlationId);
            return BadRequest();
        }

        PharmacySubscriptionRequest? checkoutRequest = null;
        if (orderId is not null && orderId.StartsWith(PharmacySubscriptionCashfree.ReferencePrefix, StringComparison.Ordinal))
        {
            checkoutRequest = await db.PharmacySubscriptionRequests.AsNoTracking()
                .SingleOrDefaultAsync(x => x.PaymentReference == orderId, ct);
        }

        var signatureValid = await gateway.VerifyWebhookSignatureAsync(
            raw,
            timestamp,
            signature,
            checkoutRequest?.PlatformCredentialVersionId,
            ct);

        if (!signatureValid)
        {
            logger.LogWarning("Rejected unauthenticated subscription webhook OrderId={OrderId} CorrelationId={CorrelationId}",
                orderId ?? linkReference, correlationId);
            return Unauthorized();
        }

        var targetRef = orderId ?? linkReference;
        if (targetRef is null || !targetRef.StartsWith(PharmacySubscriptionCashfree.ReferencePrefix, StringComparison.Ordinal))
            return Ok();

        var eventKey = $"{eventType}:{targetRef}:{timestamp}";
        if (await db.PlatformSubscriptionWebhookEvents.AsNoTracking().AnyAsync(e => e.EventId == eventKey, ct))
            return Ok();

        if (orderId is not null)
        {
            if (checkoutRequest is null)
                return Ok();

            PharmacySubscriptionCashfree.VerifiedOrderPayment verified;
            try
            {
                verified = await gateway.FindOrderWithPaymentAsync(checkoutRequest, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException || ex is TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Subscription webhook reconciliation failed OrderId={OrderId} CorrelationId={CorrelationId}",
                    orderId, correlationId);
                return StatusCode(502);
            }

            var cashfreeOrder = verified.Order;
            if (cashfreeOrder is null ||
                !cashfreeOrder.Matches(orderId, checkoutRequest.QuotedAmountPaise / 100m) ||
                !string.Equals(cashfreeOrder.Status, "PAID", StringComparison.OrdinalIgnoreCase))
            {
                return Ok();
            }

            await provisioning.ProvisionFromPaidOrderAsync(checkoutRequest.Id, ct, verified.Snapshot);
            await RecordWebhookEventAsync(eventKey, eventType ?? "PAYMENT_SUCCESS_WEBHOOK", orderId, ct);
            return Ok();
        }

        var request = await db.PharmacySubscriptionRequests.AsNoTracking()
            .SingleOrDefaultAsync(x => x.PaymentReference == linkReference, ct);
        if (request is null)
            return Ok();

        var confirmResult = await ConfirmPayment(request, ct);
        await RecordWebhookEventAsync(eventKey, eventType ?? "PAYMENT_LINK_EVENT", linkReference, ct);
        return confirmResult;
    }

    private async Task RecordWebhookEventAsync(string eventId, string eventType, string? orderId, CancellationToken ct)
    {
        try
        {
            db.PlatformSubscriptionWebhookEvents.Add(new PlatformSubscriptionWebhookEvent
            {
                EventId = eventId,
                EventType = eventType,
                OrderId = orderId,
                ProcessedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Concurrent duplicate webhook event already recorded.
        }
    }

    private async Task<IActionResult> SendPaymentLink(int id, CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var reviewerId))
            return Unauthorized();
        if (!await gateway.IsConfiguredAsync(ct) || !TryInvitePage(out _))
            return StatusCode(503, new { message = "Configure the platform Cashfree credentials, public API URL and invitation URL first." });

        var request = await db.PharmacySubscriptionRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (request is null)
            return NotFound();

        if (request.Status == "Pending")
        {
            if (await db.Users.AnyAsync(x => x.Email != null && x.Email.ToLower() == request.Email, ct))
                return Conflict(new { message = "This email already has a PMS account." });

            var reference = $"{PharmacySubscriptionCashfree.ReferencePrefix}{Guid.NewGuid():N}";
            var now = DateTime.UtcNow;
            await db.PharmacySubscriptionRequests.Where(x => x.Id == id && x.Status == "Pending")
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "AwaitingPayment")
                    .SetProperty(x => x.PaymentReference, reference)
                    .SetProperty(x => x.ReviewedAt, (DateTime?)now)
                    .SetProperty(x => x.ReviewedByUserId, (int?)reviewerId), ct);
            request = await db.PharmacySubscriptionRequests.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        }
        if (request.Status != "AwaitingPayment" || request.PaymentReference?.StartsWith(PharmacySubscriptionCashfree.ReferencePrefix, StringComparison.Ordinal) != true)
            return Conflict(new { message = "This request cannot receive a payment link in its current state." });

        CashfreeLink link;
        try
        {
            link = await gateway.GetOrCreateAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Cashfree payment link request failed for subscription {RequestId}", id);
            return StatusCode(502, new { message = "Could not get the Cashfree link. Retry approval to recover the same link." });
        }

        if (!MatchesQuote(request, link))
            return Conflict(new { message = "Cashfree returned a link that does not match this subscription quote." });

        if (link.IsPaid)
            return await RecordPayment(request, link, ct);

        if (link.Status != "ACTIVE" || !Uri.TryCreate(link.Url, UriKind.Absolute, out var paymentUrl) ||
            paymentUrl.Scheme != Uri.UriSchemeHttps)
            return Conflict(new { message = "The Cashfree link is unavailable. If it expired or was cancelled, submit a new request." });

        var current = await db.PharmacySubscriptionRequests
            .Where(x => x.Id == id && x.Status == "AwaitingPayment" &&
                (x.CashfreePaymentLinkId == null || x.CashfreePaymentLinkId == link.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.CashfreePaymentLinkId, link.Id), ct);
        if (current == 0)
            return await StateConflict(id, ct);

        try
        {
            await email.SendPharmacySubscriptionPaymentLinkAsync(request.Email, request.FullName, link.Url);
            return Ok(new { id, status = "AwaitingPayment", paymentUrl = link.Url, emailSent = true });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Payment link email failed for subscription request {RequestId}", id);
            return Ok(new { id, status = "AwaitingPayment", paymentUrl = link.Url, emailSent = false,
                message = "Retry approval to email the same payment link." });
        }
    }

    private async Task<IActionResult> ConfirmPayment(PharmacySubscriptionRequest request, CancellationToken ct)
    {
        if (request.Status == "Paid")
            return await Invite(request, request.ReviewedByUserId!.Value, ct);

        if (request.PaidAt.HasValue)
            return Ok(new { request.Id, request.Status, request.PaidAt });

        if (request.Status != "AwaitingPayment" || request.PaymentReference?.StartsWith(PharmacySubscriptionCashfree.ReferencePrefix, StringComparison.Ordinal) != true)
            return Conflict(new { message = "This request is not awaiting a Cashfree payment." });

        if (!await gateway.IsConfiguredAsync(ct))
            return StatusCode(503, new { message = "Configure the platform Cashfree credentials." });

        CashfreeLink? link;
        try
        {
            link = await gateway.FindAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Cashfree reconciliation failed for subscription {RequestId}", request.Id);
            return StatusCode(502, new { message = "Could not verify the payment with Cashfree. Retry reconciliation." });
        }

        if (link is null)
            return Conflict(new { message = "No matching Cashfree payment link was found." });

        if (!MatchesQuote(request, link))
            return Conflict(new { message = "Cashfree link does not match the subscription quote." });

        return await RecordPayment(request, link, ct);
    }

    private async Task<IActionResult> RecordPayment(PharmacySubscriptionRequest request, CashfreeLink link,
        CancellationToken ct)
    {
        if (!link.IsPaid)
            return Conflict(new { message = "The full subscription payment has not been captured." });

        var now = DateTime.UtcNow;
        var changed = await db.PharmacySubscriptionRequests
            .Where(x => x.Id == request.Id && x.Status == "AwaitingPayment" &&
                x.PaymentReference == link.Id &&
                (x.CashfreePaymentLinkId == null || x.CashfreePaymentLinkId == link.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "Paid")
                .SetProperty(x => x.PaidAt, (DateTime?)now)
                .SetProperty(x => x.CashfreePaymentLinkId, link.Id), ct);

        var current = await db.PharmacySubscriptionRequests.AsNoTracking()
            .SingleAsync(x => x.Id == request.Id, ct);
        if (changed == 1 || current.Status == "Paid")
        {
            var resolution = await gateway.ResolveCredentialsForRequestAsync(current, ct);
            var env = resolution.IsSuccess
                ? PharmacySubscriptionCashfree.ToCheckoutMode(resolution.Credentials!.Environment)
                : "sandbox";
            var snapshot = new ConfirmedPaymentSnapshot(
                ConfirmedPaymentId: link.Id,
                PaidAmountPaise: (long)Math.Round(link.AmountPaid * 100m, MidpointRounding.AwayFromZero),
                Currency: link.Currency,
                PaymentMethod: null,
                Provider: "Cashfree",
                Environment: env,
                PaidAt: current.PaidAt ?? now,
                ReconciliationStatus: "Verified");
            await provisioning.EnsurePurchaseEventForPaidRequestAsync(current.Id, snapshot, false, ct);
            return await Invite(current, current.ReviewedByUserId!.Value, ct);
        }
        if (current.PaidAt.HasValue)
            return Ok(new { current.Id, current.Status, current.PaidAt });
        return await StateConflict(request.Id, ct);
    }

    private static bool MatchesQuote(PharmacySubscriptionRequest request, CashfreeLink link) =>
        link.Matches(request.PaymentReference!, request.QuotedAmountPaise / 100m) &&
        (request.CashfreePaymentLinkId == null || request.CashfreePaymentLinkId == link.Id);

    private bool TryInvitePage(out Uri? page) =>
        Uri.TryCreate(configuration["PharmacyFrontend:SubscriptionInviteUrl"], UriKind.Absolute, out page) &&
        (page.Scheme == Uri.UriSchemeHttps || (page.IsLoopback && page.Scheme == Uri.UriSchemeHttp)) &&
        string.IsNullOrEmpty(page.Fragment);

    private async Task<IActionResult> StateConflict(int id, CancellationToken ct)
    {
        if (!await db.PharmacySubscriptionRequests.AnyAsync(x => x.Id == id, ct))
            return NotFound();
        return Conflict(new { message = "The request status changed. Reload the request and try again." });
    }
}
