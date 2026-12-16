using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuthDemo.Data;
using AuthDemo.Models;
using Microsoft.EntityFrameworkCore;

namespace AuthDemo.Services;

public static class SubscriptionGatewayErrorCodes
{
    public const string NotConfigured = "SUBSCRIPTION_GATEWAY_NOT_CONFIGURED";
    public const string Malformed = "SUBSCRIPTION_GATEWAY_MALFORMED";
    public const string DecryptionFailed = "SUBSCRIPTION_GATEWAY_DECRYPTION_FAILED";
    public const string WebhookUrlMissing = "SUBSCRIPTION_WEBHOOK_URL_MISSING";
    public const string CredentialsRejected = "SUBSCRIPTION_GATEWAY_CREDENTIALS_REJECTED";
    public const string GatewayRejected = "SUBSCRIPTION_GATEWAY_REJECTED";
    public const string Unavailable = "SUBSCRIPTION_GATEWAY_UNAVAILABLE";
    public const string OrderCreationFailed = "SUBSCRIPTION_ORDER_CREATION_FAILED";
    public const string ReconciliationPending = "SUBSCRIPTION_RECONCILIATION_PENDING";
    public const string OrderExpired = "SUBSCRIPTION_ORDER_EXPIRED";
    public const string IdempotencyConflict = "IDEMPOTENCY_KEY_CONFLICT";
    public const string InvalidReturnUrl = "INVALID_RETURN_URL";
}

public sealed record PlatformCashfreeCredentials(
    int? VersionId,
    string Environment,
    string AppId,
    string SecretKey,
    string Source);

public sealed record PlatformCredentialResolution(
    PlatformCashfreeCredentials? Credentials,
    string? ErrorCode,
    string? ErrorMessage,
    int HttpStatusCode)
{
    public bool IsSuccess => Credentials is not null;

    public static PlatformCredentialResolution Ok(PlatformCashfreeCredentials creds) =>
        new(creds, null, null, 200);

    public static PlatformCredentialResolution Fail(string code, string message, int statusCode = 503) =>
        new(null, code, message, statusCode);
}

public sealed record PlatformGatewayVerificationResult(
    bool Verified,
    string? Environment,
    bool WebhookUrlConfigured,
    string? ErrorCode,
    string? ErrorMessage,
    int HttpStatusCode);

public sealed record CheckoutOrderCreationResult(
    PmsCashfreeOrders.Order Order,
    int? PlatformCredentialVersionId,
    string CheckoutMode);

public sealed record CheckoutOrderPreparationResult(
    bool Success,
    PmsCashfreeOrders.Order? Order,
    int? PlatformCredentialVersionId,
    string? CheckoutMode,
    string? ErrorCode,
    string? ErrorMessage,
    int HttpStatusCode,
    bool Retryable)
{
    public static CheckoutOrderPreparationResult Ok(
        PmsCashfreeOrders.Order order,
        int? versionId,
        string checkoutMode) =>
        new(true, order, versionId, checkoutMode, null, null, 200, false);

    public static CheckoutOrderPreparationResult Fail(
        string errorCode,
        string errorMessage,
        int httpStatusCode,
        bool retryable) =>
        new(false, null, null, null, errorCode, errorMessage, httpStatusCode, retryable);
}

public sealed class PharmacySubscriptionCashfree(
    IConfiguration config,
    PmsCashfreeSupport cashfree,
    AppDbContext db,
    ILogger<PharmacySubscriptionCashfree> logger)
{
    public const string WebhookPath = "/api/webhooks/pharmacy-subscriptions/cashfree";
    public const string ReferencePrefix = "cfsub-";
    public const int PlatformProfileId = 0;

    public static string ToCheckoutMode(string? environment) =>
        PmsCashfreeSupport.IsLiveEnvironment(environment) ? "production" : "sandbox";

    public string? GetWebhookUrl() => cashfree.WebhookUrl(WebhookPath);

    public bool IsWebhookUrlConfigured() => GetWebhookUrl() is not null;

    public async Task<PlatformCredentialResolution> ResolveActiveCredentialsAsync(CancellationToken ct)
    {
        // Environment variables / deployment configuration override DB defaults when credentials are explicitly supplied.
        var cfgAppId = config["SubscriptionCashfree:AppId"]?.Trim();
        var cfgSecret = config["SubscriptionCashfree:SecretKey"]?.Trim();
        var cfgEnvRaw = config["SubscriptionCashfree:Environment"]?.Trim();

        if (!string.IsNullOrWhiteSpace(cfgAppId) || !string.IsNullOrWhiteSpace(cfgSecret))
        {
            var cfgEnv = string.IsNullOrWhiteSpace(cfgEnvRaw)
                ? "Test"
                : PmsCashfreeSupport.NormalizeEnvironment(cfgEnvRaw);
            if (string.IsNullOrWhiteSpace(cfgAppId) ||
                cfgAppId.Any(char.IsWhiteSpace) ||
                string.IsNullOrWhiteSpace(cfgSecret) ||
                cfgEnv is not ("Test" or "Live"))
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.Malformed,
                    "Platform subscription payment configuration is incomplete or invalid.");
            }

            return PlatformCredentialResolution.Ok(new PlatformCashfreeCredentials(
                null,
                cfgEnv,
                cfgAppId,
                cfgSecret,
                "Configuration"));
        }

        var profile = await db.PharmacyPaymentProfiles.AsNoTracking()
            .SingleOrDefaultAsync(x => x.PharmacyId == PlatformProfileId, ct);

        if (profile is not null)
        {
            var hasAnyGatewayField =
                !string.IsNullOrWhiteSpace(profile.PlatformAppId) ||
                !string.IsNullOrWhiteSpace(profile.EncryptedPlatformSecret) ||
                !string.IsNullOrWhiteSpace(profile.PlatformEnvironment);

            if (!hasAnyGatewayField)
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.NotConfigured,
                    "Online subscription payments are not configured.");
            }

            var normalizedEnv = PmsCashfreeSupport.NormalizeEnvironment(profile.PlatformEnvironment);
            if (string.IsNullOrWhiteSpace(profile.PlatformAppId) ||
                profile.PlatformAppId.Any(char.IsWhiteSpace) ||
                string.IsNullOrWhiteSpace(profile.EncryptedPlatformSecret) ||
                normalizedEnv is not ("Test" or "Live"))
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.Malformed,
                    "Platform subscription payment configuration is incomplete or invalid.");
            }

            try
            {
                var secret = cashfree.Decrypt(profile.EncryptedPlatformSecret);
                return PlatformCredentialResolution.Ok(new PlatformCashfreeCredentials(
                    profile.ActivePlatformCredentialVersionId,
                    normalizedEnv,
                    profile.PlatformAppId,
                    secret,
                    "Database"));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.DecryptionFailed,
                    "Subscription payment credentials could not be decrypted.");
            }
        }

        return PlatformCredentialResolution.Fail(
            SubscriptionGatewayErrorCodes.NotConfigured,
            "Online subscription payments are not configured.");
    }

    public async Task<PlatformCredentialResolution> ResolveCredentialsForRequestAsync(
        PharmacySubscriptionRequest request,
        CancellationToken ct)
    {
        if (request.PlatformCredentialVersionId.HasValue)
        {
            var version = await db.PlatformCashfreeCredentialVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == request.PlatformCredentialVersionId.Value, ct);

            if (version is null ||
                version.Environment is not ("Test" or "Live") ||
                string.IsNullOrWhiteSpace(version.AppId) ||
                string.IsNullOrWhiteSpace(version.EncryptedSecret))
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.NotConfigured,
                    "The credential version bound to this order is unavailable.");
            }

            try
            {
                var secret = cashfree.Decrypt(version.EncryptedSecret);
                return PlatformCredentialResolution.Ok(new PlatformCashfreeCredentials(
                    version.Id,
                    version.Environment,
                    version.AppId,
                    secret,
                    "DatabaseVersion"));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.DecryptionFailed,
                    "The credential version bound to this order could not be decrypted.");
            }
        }

        if (request.GatewaySettingsId.HasValue)
        {
            var legacy = await db.BranchGatewaySettings.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == request.GatewaySettingsId.Value, ct);

            if (legacy is null ||
                legacy.Environment is not ("Test" or "Live") ||
                string.IsNullOrWhiteSpace(legacy.KeyId) ||
                string.IsNullOrWhiteSpace(legacy.EncryptedKeySecret))
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.NotConfigured,
                    "The legacy credential version bound to this order is unavailable.");
            }

            try
            {
                var secret = cashfree.Decrypt(legacy.EncryptedKeySecret);
                return PlatformCredentialResolution.Ok(new PlatformCashfreeCredentials(
                    null,
                    legacy.Environment,
                    legacy.KeyId,
                    secret,
                    "LegacyGatewayVersion"));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
            {
                return PlatformCredentialResolution.Fail(
                    SubscriptionGatewayErrorCodes.DecryptionFailed,
                    "The legacy credential version bound to this order could not be decrypted.");
            }
        }

        return await ResolveActiveCredentialsAsync(ct);
    }

    public async Task<bool> IsOrderGatewayConfiguredAsync(CancellationToken ct) =>
        (await ResolveActiveCredentialsAsync(ct)).IsSuccess;

    public async Task<bool> IsConfiguredAsync(CancellationToken ct) =>
        await IsOrderGatewayConfiguredAsync(ct) && IsWebhookUrlConfigured();

    public async Task<PlatformGatewayVerificationResult> VerifyActiveCredentialsAsync(CancellationToken ct)
    {
        var resolution = await ResolveActiveCredentialsAsync(ct);
        if (!resolution.IsSuccess)
        {
            return new PlatformGatewayVerificationResult(
                false,
                null,
                IsWebhookUrlConfigured(),
                resolution.ErrorCode,
                resolution.ErrorMessage,
                resolution.HttpStatusCode);
        }

        var creds = resolution.Credentials!;
        try
        {
            using var client = cashfree.Client(creds.Environment, creds.AppId, creds.SecretKey);
            using var response = await client.GetAsync("orders/pms-connectivity-probe", ct);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            {
                return new PlatformGatewayVerificationResult(
                    true,
                    creds.Environment,
                    IsWebhookUrlConfigured(),
                    null,
                    null,
                    200);
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new PlatformGatewayVerificationResult(
                    false,
                    creds.Environment,
                    IsWebhookUrlConfigured(),
                    SubscriptionGatewayErrorCodes.CredentialsRejected,
                    "Cashfree rejected the configured platform credentials.",
                    502);
            }

            return new PlatformGatewayVerificationResult(
                false,
                creds.Environment,
                IsWebhookUrlConfigured(),
                SubscriptionGatewayErrorCodes.Unavailable,
                "Cashfree did not verify access to the platform account.",
                502);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new PlatformGatewayVerificationResult(
                false,
                creds.Environment,
                IsWebhookUrlConfigured(),
                SubscriptionGatewayErrorCodes.Unavailable,
                "Platform merchant connectivity could not be verified.",
                503);
        }
    }

    public static bool IsWebhookTimestampValid(string? timestamp)
    {
        if (!long.TryParse(timestamp, out var rawTs) || rawTs <= 0)
            return false;

        // Support both Unix seconds and Unix milliseconds.
        var tsSeconds = rawTs > 1_000_000_000_000L ? rawTs / 1000 : rawTs;
        var nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return Math.Abs(nowSeconds - tsSeconds) <= 900;
    }

    public async Task<bool> VerifyWebhookSignatureAsync(
        byte[] rawBody,
        string timestamp,
        string signature,
        int? boundVersionId,
        CancellationToken ct)
    {
        if (!IsWebhookTimestampValid(timestamp))
            return false;

        if (boundVersionId.HasValue)
        {
            var version = await db.PlatformCashfreeCredentialVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == boundVersionId.Value, ct);
            if (version is null || string.IsNullOrWhiteSpace(version.EncryptedSecret))
                return false;

            try
            {
                var secret = cashfree.Decrypt(version.EncryptedSecret);
                return PmsCashfreeSupport.VerifyWebhook(rawBody, timestamp, signature, secret);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
            {
                return false;
            }
        }

        var active = await ResolveActiveCredentialsAsync(ct);
        if (active.IsSuccess &&
            PmsCashfreeSupport.VerifyWebhook(rawBody, timestamp, signature, active.Credentials!.SecretKey))
        {
            return true;
        }

        var versions = await db.PlatformCashfreeCredentialVersions.AsNoTracking()
            .OrderByDescending(x => x.Id)
            .ToListAsync(ct);

        foreach (var v in versions)
        {
            if (string.IsNullOrWhiteSpace(v.EncryptedSecret))
                continue;
            try
            {
                var secret = cashfree.Decrypt(v.EncryptedSecret);
                if (PmsCashfreeSupport.VerifyWebhook(rawBody, timestamp, signature, secret))
                    return true;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
            {
                // Continue checking other stored versions.
            }
        }

        return false;
    }

    public async Task<CheckoutOrderPreparationResult> PrepareCheckoutOrderAsync(
        PlatformCashfreeCredentials creds,
        string orderId,
        decimal amountInr,
        string customerId,
        string customerName,
        string customerEmail,
        string customerPhone,
        string returnUrl,
        string idempotencyKey,
        string correlationId,
        CancellationToken ct)
    {
        var notifyUrl = GetWebhookUrl();
        if (notifyUrl is null)
        {
            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.WebhookUrlMissing,
                "Subscription payment webhook URL is not configured.",
                503,
                false);
        }

        var mode = ToCheckoutMode(creds.Environment);
        using var client = cashfree.Client(creds.Environment, creds.AppId, creds.SecretKey);

        // Stage 1: lookup existing order by deterministic orderId
        try
        {
            using var lookupResponse = await client.GetAsync($"orders/{Uri.EscapeDataString(orderId)}", ct);
            if (lookupResponse.StatusCode != HttpStatusCode.NotFound)
            {
                var lookupReqId = ExtractUpstreamRequestId(lookupResponse);
                if (!lookupResponse.IsSuccessStatusCode)
                {
                    var providerCode = await ExtractSanitizedProviderErrorCodeAsync(lookupResponse, ct);
                    logger.LogWarning(
                        "Cashfree subscription checkout failed at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId} UpstreamStatus={UpstreamStatus} ProviderCode={ProviderCode} UpstreamRequestId={UpstreamRequestId}",
                        "lookup", orderId, correlationId, (int)lookupResponse.StatusCode, providerCode, lookupReqId);

                    return MapHttpFailure("lookup", lookupResponse.StatusCode);
                }

                var existing = await lookupResponse.Content.ReadFromJsonAsync<PmsCashfreeOrders.Order>(ct);
                var existingValidation = ValidatePreparedOrder(existing, orderId, amountInr, mode, creds.VersionId, correlationId);
                if (existingValidation is not null)
                    return existingValidation;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            var stage = ex is JsonException ? "parse" : "lookup";
            logger.LogWarning(ex,
                "Cashfree subscription checkout exception at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId}",
                stage, orderId, correlationId);
            return CheckoutOrderPreparationResult.Fail(
                ex is JsonException ? SubscriptionGatewayErrorCodes.OrderCreationFailed : SubscriptionGatewayErrorCodes.Unavailable,
                "Secure checkout is temporarily unavailable.",
                ex is JsonException ? 502 : 503,
                true);
        }

        // Stage 2: create order via POST orders
        var orderMeta = new { return_url = returnUrl, notify_url = notifyUrl };
        using var message = new HttpRequestMessage(HttpMethod.Post, "orders")
        {
            Content = JsonContent.Create(new
            {
                order_id = orderId,
                order_amount = amountInr,
                order_currency = "INR",
                customer_details = new
                {
                    customer_id = customerId,
                    customer_name = customerName,
                    customer_email = customerEmail,
                    customer_phone = customerPhone
                },
                order_meta = orderMeta
            })
        };
        message.Headers.Add("x-idempotency-key", idempotencyKey);

        HttpStatusCode? createStatus = null;
        string? createProviderCode = null;
        string? createReqId = null;
        bool shouldReconcile = false;

        try
        {
            using var response = await client.SendAsync(message, ct);
            createStatus = response.StatusCode;
            createReqId = ExtractUpstreamRequestId(response);

            if (response.IsSuccessStatusCode)
            {
                var created = await response.Content.ReadFromJsonAsync<PmsCashfreeOrders.Order>(ct);
                var validated = ValidatePreparedOrder(created, orderId, amountInr, mode, creds.VersionId, correlationId);
                if (validated is not null)
                    return validated;

                return CheckoutOrderPreparationResult.Fail(
                    SubscriptionGatewayErrorCodes.OrderCreationFailed,
                    "Secure checkout is temporarily unavailable.",
                    502,
                    true);
            }

            createProviderCode = await ExtractSanitizedProviderErrorCodeAsync(response, ct);
            logger.LogWarning(
                "Cashfree subscription checkout failed at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId} UpstreamStatus={UpstreamStatus} ProviderCode={ProviderCode} UpstreamRequestId={UpstreamRequestId}",
                "create", orderId, correlationId, (int)response.StatusCode, createProviderCode, createReqId);

            // Client/auth rejections (400, 401, 403, 422) should not be obscured by reconciliation.
            if ((int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout && response.StatusCode != HttpStatusCode.TooManyRequests)
            {
                return MapHttpFailure("create", response.StatusCode);
            }

            shouldReconcile = true;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex,
                "Cashfree subscription checkout failed at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId}",
                "parse", orderId, correlationId);
            shouldReconcile = true;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "Cashfree subscription checkout transport/timeout at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId}",
                "create", orderId, correlationId);
            shouldReconcile = true;
        }

        // Stage 3: reconcile uncertain create outcome by orderId
        if (shouldReconcile)
        {
            try
            {
                using var reconcileResponse = await client.GetAsync($"orders/{Uri.EscapeDataString(orderId)}", ct);
                var reconcileReqId = ExtractUpstreamRequestId(reconcileResponse);

                if (reconcileResponse.IsSuccessStatusCode)
                {
                    var reconciled = await reconcileResponse.Content.ReadFromJsonAsync<PmsCashfreeOrders.Order>(ct);
                    var validated = ValidatePreparedOrder(reconciled, orderId, amountInr, mode, creds.VersionId, correlationId);
                    if (validated is not null)
                        return validated;
                }

                if (reconcileResponse.StatusCode == HttpStatusCode.NotFound && createStatus.HasValue)
                {
                    return MapHttpFailure("create", createStatus.Value);
                }

                var reconcileProviderCode = await ExtractSanitizedProviderErrorCodeAsync(reconcileResponse, ct);
                logger.LogWarning(
                    "Cashfree subscription checkout failed at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId} UpstreamStatus={UpstreamStatus} ProviderCode={ProviderCode} UpstreamRequestId={UpstreamRequestId} OriginalCreateStatus={OriginalCreateStatus}",
                    "reconcile", orderId, correlationId, (int)reconcileResponse.StatusCode, reconcileProviderCode, reconcileReqId, createStatus.HasValue ? (int)createStatus.Value : null);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex,
                    "Cashfree subscription checkout exception at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId} OriginalCreateStatus={OriginalCreateStatus}",
                    "reconcile", orderId, correlationId, createStatus.HasValue ? (int)createStatus.Value : null);
            }

            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.ReconciliationPending,
                "Secure checkout is temporarily unavailable. Please retry in a moment.",
                503,
                true);
        }

        return CheckoutOrderPreparationResult.Fail(
            SubscriptionGatewayErrorCodes.OrderCreationFailed,
            "Secure checkout is temporarily unavailable.",
            502,
            true);
    }

    private CheckoutOrderPreparationResult? ValidatePreparedOrder(
        PmsCashfreeOrders.Order? order,
        string expectedOrderId,
        decimal expectedAmountInr,
        string checkoutMode,
        int? versionId,
        string correlationId)
    {
        if (order is null || !order.Matches(expectedOrderId, expectedAmountInr))
        {
            logger.LogWarning(
                "Cashfree subscription checkout failed at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId} Reason=OrderMismatch",
                "parse", expectedOrderId, correlationId);
            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.OrderCreationFailed,
                "Secure checkout is temporarily unavailable.",
                502,
                true);
        }

        if (string.Equals(order.Status, "PAID", StringComparison.OrdinalIgnoreCase))
        {
            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.IdempotencyConflict,
                "This checkout session has already been paid.",
                409,
                false);
        }

        if (string.Equals(order.Status, "EXPIRED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(order.Status, "TERMINATED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(order.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase) ||
            (order.ExpiresAt.HasValue && order.ExpiresAt.Value <= DateTimeOffset.UtcNow))
        {
            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.OrderExpired,
                "This checkout session has expired. Please start a new checkout.",
                409,
                false);
        }

        if (string.IsNullOrWhiteSpace(order.SessionId))
        {
            logger.LogWarning(
                "Cashfree subscription checkout failed at Stage={Stage} OrderId={OrderId} CorrelationId={CorrelationId} Reason=MissingPaymentSession",
                "parse", expectedOrderId, correlationId);
            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.OrderCreationFailed,
                "Cashfree did not return a payment session.",
                502,
                true);
        }

        return CheckoutOrderPreparationResult.Ok(order, versionId, checkoutMode);
    }

    private static CheckoutOrderPreparationResult MapHttpFailure(string stage, HttpStatusCode status)
    {
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.GatewayRejected,
                "Payment gateway rejected the configured platform credentials.",
                502,
                false);
        }

        if ((int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout && status != HttpStatusCode.TooManyRequests)
        {
            return CheckoutOrderPreparationResult.Fail(
                SubscriptionGatewayErrorCodes.GatewayRejected,
                "Payment gateway rejected the checkout order request.",
                502,
                false);
        }

        return CheckoutOrderPreparationResult.Fail(
            stage == "lookup" ? SubscriptionGatewayErrorCodes.Unavailable : SubscriptionGatewayErrorCodes.OrderCreationFailed,
            "Secure checkout is temporarily unavailable.",
            status == HttpStatusCode.ServiceUnavailable ? 503 : 502,
            true);
    }

    private static string? ExtractUpstreamRequestId(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("x-request-id", out var values))
        {
            var raw = values.FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(raw) && raw.Length <= 64 && Regex.IsMatch(raw, "^[A-Za-z0-9_.:-]+$"))
                return raw;
        }
        return null;
    }

    private static async Task<string?> ExtractSanitizedProviderErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(text) || text.Length > 4096)
                return null;

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            foreach (var prop in new[] { "code", "type" })
            {
                if (root.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String)
                {
                    var s = val.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(s) && s.Length <= 64 && Regex.IsMatch(s, "^[A-Za-z0-9_.-]+$"))
                        return s;
                }
            }
        }
        catch
        {
            // Ignore unparseable provider error bodies.
        }
        return null;
    }

    public async Task<PmsCashfreeOrders.Order?> FindOrderAsync(PharmacySubscriptionRequest request, CancellationToken ct)
    {
        var resolution = await ResolveCredentialsForRequestAsync(request, ct);
        if (!resolution.IsSuccess)
            throw new InvalidOperationException(resolution.ErrorMessage ?? "Platform Cashfree credentials are not configured.");

        var creds = resolution.Credentials!;
        using var client = cashfree.Client(creds.Environment, creds.AppId, creds.SecretKey);
        return await PmsCashfreeOrders.FindAsync(client, request.PaymentReference!, ct);
    }

    public sealed record VerifiedOrderPayment(
        PmsCashfreeOrders.Order? Order,
        ConfirmedPaymentSnapshot? Snapshot);

    public async Task<VerifiedOrderPayment> FindOrderWithPaymentAsync(PharmacySubscriptionRequest request, CancellationToken ct)
    {
        var resolution = await ResolveCredentialsForRequestAsync(request, ct);
        if (!resolution.IsSuccess)
            throw new InvalidOperationException(resolution.ErrorMessage ?? "Platform Cashfree credentials are not configured.");

        var creds = resolution.Credentials!;
        var environment = ToCheckoutMode(creds.Environment);
        using var client = cashfree.Client(creds.Environment, creds.AppId, creds.SecretKey);
        var order = await PmsCashfreeOrders.FindAsync(client, request.PaymentReference!, ct);
        if (order is null)
            return new VerifiedOrderPayment(null, null);

        PmsCashfreeOrders.ConfirmedPayment? payment = null;
        if (string.Equals(order.Status, "PAID", StringComparison.OrdinalIgnoreCase))
            payment = await PmsCashfreeOrders.FindSuccessfulPaymentAsync(client, request.PaymentReference!, ct);

        var paidAmountPaise = payment is { Amount: > 0 }
            ? (long)Math.Round(payment.Amount * 100m, MidpointRounding.AwayFromZero)
            : (long)Math.Round(order.Amount * 100m, MidpointRounding.AwayFromZero);

        var snapshot = new ConfirmedPaymentSnapshot(
            ConfirmedPaymentId: payment?.PaymentId ?? order.Id,
            PaidAmountPaise: paidAmountPaise,
            Currency: !string.IsNullOrWhiteSpace(payment?.Currency) ? payment.Currency : order.Currency,
            PaymentMethod: payment?.Method,
            Provider: "Cashfree",
            Environment: environment,
            PaidAt: payment?.PaidAt?.UtcDateTime ?? DateTime.UtcNow,
            ReconciliationStatus: "Verified");

        return new VerifiedOrderPayment(order, snapshot);
    }

    public async Task<CashfreeLink> GetOrCreateAsync(PharmacySubscriptionRequest request, CancellationToken ct)
    {
        var creds = await RequireActiveCredentialsAsync(ct);
        using var client = cashfree.Client(creds.Environment, creds.AppId, creds.SecretKey);
        return await PmsCashfreeSupport.GetOrCreateLinkAsync(client, request.PaymentReference!,
            request.QuotedAmountPaise / 100m, $"PMS subscription request #{request.Id}",
            new { customer_name = request.FullName, customer_email = request.Email, customer_phone = request.Phone },
            GetWebhookUrl()!, ct);
    }

    public async Task<CashfreeLink?> FindAsync(PharmacySubscriptionRequest request, CancellationToken ct)
    {
        var resolution = await ResolveCredentialsForRequestAsync(request, ct);
        if (!resolution.IsSuccess)
            throw new InvalidOperationException(resolution.ErrorMessage ?? "Platform Cashfree credentials are not configured.");

        var creds = resolution.Credentials!;
        using var client = cashfree.Client(creds.Environment, creds.AppId, creds.SecretKey);
        return await PmsCashfreeSupport.FindLinkAsync(client, request.PaymentReference!, ct);
    }

    private async Task<PlatformCashfreeCredentials> RequireActiveCredentialsAsync(CancellationToken ct)
    {
        var resolution = await ResolveActiveCredentialsAsync(ct);
        return resolution.IsSuccess
            ? resolution.Credentials!
            : throw new InvalidOperationException(resolution.ErrorMessage ?? "Platform Cashfree credentials are not configured.");
    }
}
