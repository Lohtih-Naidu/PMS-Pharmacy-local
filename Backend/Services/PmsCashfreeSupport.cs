using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using AuthDemo.Models;

namespace AuthDemo.Services;

public static class CashfreeGatewayErrorCode
{
    public const string AuthenticationFailed = "GATEWAY_AUTHENTICATION_FAILED";
    public const string AccessDenied = "GATEWAY_ACCESS_DENIED";
    public const string EnvironmentMismatch = "GATEWAY_ENVIRONMENT_MISMATCH";
    public const string ReferenceNotFound = "GATEWAY_REFERENCE_NOT_FOUND";
    public const string RateLimited = "GATEWAY_RATE_LIMITED";
    public const string Unavailable = "GATEWAY_UNAVAILABLE";
    public const string Timeout = "GATEWAY_TIMEOUT";
    public const string ResponseInvalid = "GATEWAY_RESPONSE_INVALID";
    public const string CredentialDecryptionFailed = "GATEWAY_CREDENTIAL_DECRYPTION_FAILED";
}

public sealed class CashfreeGatewayException : Exception
{
    public string Code { get; }
    public int HttpStatus { get; }
    public int? UpstreamStatusCode { get; }
    public string? ProviderErrorCode { get; }
    public string? UpstreamRequestId { get; }

    public CashfreeGatewayException(
        string code,
        string safeMessage,
        int httpStatus = 502,
        int? upstreamStatusCode = null,
        string? providerErrorCode = null,
        string? upstreamRequestId = null,
        Exception? innerException = null)
        : base(safeMessage, innerException)
    {
        Code = code;
        HttpStatus = httpStatus;
        UpstreamStatusCode = upstreamStatusCode;
        ProviderErrorCode = providerErrorCode;
        UpstreamRequestId = upstreamRequestId;
    }
}

public sealed class PmsCashfreeSupport
{
    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _factory;
    public PmsCashfreeSupport(IConfiguration config, IHttpClientFactory factory)
    { _config = config; _factory = factory; }

    private byte[] EncryptionKey()
    {
        var key = _config["PaymentGateway:CredentialEncryptionKey"];
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("PaymentGateway credential encryption key is not configured.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(key); }
        catch (FormatException) { throw new InvalidOperationException("Credential encryption key must be base64-encoded."); }
        if (bytes.Length != 32) throw new InvalidOperationException("Credential encryption key must decode to 32 bytes.");
        return bytes;
    }
    public string Encrypt(string secret)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(secret);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(EncryptionKey(), 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);
        return Convert.ToBase64String(nonce.Concat(tag).Concat(ciphertext).ToArray());
    }
    public string Decrypt(string encrypted)
    {
        var bytes = Convert.FromBase64String(encrypted);
        if (bytes.Length < 28) throw new InvalidOperationException("Invalid encrypted gateway credentials.");
        var plaintext = new byte[bytes.Length - 28];
        using var aes = new AesGcm(EncryptionKey(), 16);
        aes.Decrypt(bytes.AsSpan(0,12), bytes.AsSpan(28), bytes.AsSpan(12,16), plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }
    public const int SharedMerchantBranchId = 0;
    public const string SandboxBaseUrl = "https://sandbox.cashfree.com/pg/";
    public const string ProductionBaseUrl = "https://api.cashfree.com/pg/";

    public static bool IsLiveEnvironment(string? environment) =>
        string.Equals(environment?.Trim(), "Live", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(environment?.Trim(), "Production", StringComparison.OrdinalIgnoreCase);

    public static string? NormalizeEnvironment(string? environment)
    {
        var trimmed = environment?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;
        if (string.Equals(trimmed, "Live", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Production", StringComparison.OrdinalIgnoreCase))
            return "Live";
        if (string.Equals(trimmed, "Test", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "Sandbox", StringComparison.OrdinalIgnoreCase))
            return "Test";
        return null;
    }

    public static string MerchantFingerprint(string environment, string keyId)
    {
        var env = NormalizeEnvironment(environment) ?? environment.Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{env}:{keyId.Trim()}"));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public HttpClient Client(BranchGatewaySettings merchant)
    {
        string secret;
        try { secret = Decrypt(merchant.EncryptedKeySecret); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
        {
            throw new CashfreeGatewayException(
                CashfreeGatewayErrorCode.CredentialDecryptionFailed,
                "Stored Cashfree merchant credentials could not be decrypted.",
                httpStatus: 503,
                innerException: ex);
        }
        return Client(merchant.Environment, merchant.KeyId, secret);
    }

    public HttpClient Client(BranchGatewaySettingsVersion version)
    {
        string secret;
        try { secret = Decrypt(version.EncryptedKeySecret); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
        {
            throw new CashfreeGatewayException(
                CashfreeGatewayErrorCode.CredentialDecryptionFailed,
                "Stored Cashfree credential version could not be decrypted.",
                httpStatus: 503,
                innerException: ex);
        }
        return Client(version.Environment, version.KeyId, secret);
    }

    public HttpClient Client(string environment, string appId, string secret)
    {
        var normalized = NormalizeEnvironment(environment) ?? throw new CashfreeGatewayException(
            CashfreeGatewayErrorCode.EnvironmentMismatch,
            "Unsupported Cashfree environment configuration.",
            httpStatus: 409);
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(secret))
            throw new CashfreeGatewayException(
                CashfreeGatewayErrorCode.AuthenticationFailed,
                "Cashfree credentials are not configured.",
                httpStatus: 503);
        var client = _factory.CreateClient("PmsCashfree");
        client.BaseAddress = new Uri(normalized == "Live" ? ProductionBaseUrl : SandboxBaseUrl);
        client.DefaultRequestHeaders.Add("x-api-version", "2025-01-01");
        client.DefaultRequestHeaders.Add("x-client-id", appId);
        client.DefaultRequestHeaders.Add("x-client-secret", secret);
        return client;
    }

    public async Task ProbeCredentialsAsync(string environment, string appId, string secret, CancellationToken ct)
    {
        using var client = Client(environment, appId, secret);
        try
        {
            using var response = await client.GetAsync("orders/pms-connectivity-probe", ct);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
                return;
            await ThrowForFailedResponseAsync(response, ct);
        }
        catch (Exception ex) when (ex is not CashfreeGatewayException)
        {
            throw ClassifyTransportException(ex, ct);
        }
    }

    public static async Task<NeverReturn> ThrowForFailedResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var upstreamStatus = (int)response.StatusCode;
        var requestId = response.Headers.TryGetValues("x-request-id", out var values)
            ? values.FirstOrDefault() : null;
        string? providerCode = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("code", out var codeEl))
                    providerCode = codeEl.GetString();
            }
        }
        catch
        {
            // Ignore non-JSON error payloads; never expose raw upstream bodies.
        }

        var (code, message, httpStatus) = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => (
                CashfreeGatewayErrorCode.AuthenticationFailed,
                "Cashfree rejected the configured merchant credentials. Ask the administrator to verify the App ID, Secret Key, and environment.",
                502),
            HttpStatusCode.Forbidden => (
                CashfreeGatewayErrorCode.AccessDenied,
                "Cashfree denied access for this merchant account or API feature.",
                502),
            HttpStatusCode.NotFound => (
                CashfreeGatewayErrorCode.ReferenceNotFound,
                "The Cashfree payment reference was not found under the configured merchant and environment.",
                404),
            HttpStatusCode.TooManyRequests => (
                CashfreeGatewayErrorCode.RateLimited,
                "Cashfree rate limit reached. Retry verification shortly.",
                503),
            >= HttpStatusCode.InternalServerError => (
                CashfreeGatewayErrorCode.Unavailable,
                "Cashfree payment gateway is temporarily unavailable.",
                503),
            _ => (
                CashfreeGatewayErrorCode.ResponseInvalid,
                "Cashfree returned an unexpected error response.",
                502)
        };

        throw new CashfreeGatewayException(code, message, httpStatus, upstreamStatus, providerCode, requestId);
    }

    public static CashfreeGatewayException ClassifyTransportException(Exception ex, CancellationToken ct)
    {
        if (ex is CashfreeGatewayException cge)
            return cge;
        if (ex is TaskCanceledException && !ct.IsCancellationRequested)
            return new CashfreeGatewayException(CashfreeGatewayErrorCode.Timeout,
                "Cashfree verification timed out. Retry shortly.", httpStatus: 504, innerException: ex);
        if (ex is JsonException or KeyNotFoundException or FormatException)
            return new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid,
                "Cashfree returned an invalid or unreadable response.", httpStatus: 502, innerException: ex);
        if (ex is CryptographicException)
            return new CashfreeGatewayException(CashfreeGatewayErrorCode.CredentialDecryptionFailed,
                "Stored Cashfree credentials could not be decrypted.", httpStatus: 503, innerException: ex);
        return new CashfreeGatewayException(CashfreeGatewayErrorCode.Unavailable,
            "Could not reach the Cashfree payment gateway.", httpStatus: 503, innerException: ex);
    }

    public readonly struct NeverReturn { }

    public static bool VerifyWebhook(byte[] body, string timestamp, string signature, string secret)
    {
        if (!long.TryParse(timestamp, out _) || signature.Length != 44)
            return false;
        Span<byte> actual = stackalloc byte[32];
        if (!Convert.TryFromBase64String(signature, actual, out var length) || length != actual.Length)
            return false;
        var payload = Encoding.UTF8.GetBytes(timestamp).Concat(body).ToArray();
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static string? ReadPaidLinkEvent(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.GetProperty("type").GetString() != "PAYMENT_LINK_EVENT")
            return null;
        var data = root.GetProperty("data");
        return data.GetProperty("link_status").GetString() == "PAID"
            ? data.GetProperty("link_id").GetString() : null;
    }

    public static string? ReadLinkEventReference(byte[] body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.GetProperty("type").GetString() != "PAYMENT_LINK_EVENT")
            return null;
        var data = root.GetProperty("data");
        var status = data.GetProperty("link_status").GetString();
        return status is "PAID" or "EXPIRED" or "CANCELLED" or "TERMINATED"
            ? data.GetProperty("link_id").GetString() : null;
    }

    public static async Task<CashfreeLink?> FindLinkAsync(HttpClient client, string reference, CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync($"links/{Uri.EscapeDataString(reference)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
                await ThrowForFailedResponseAsync(response, ct);
            return await response.Content.ReadFromJsonAsync<CashfreeLink>(ct)
                ?? throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Cashfree returned an empty link.");
        }
        catch (Exception ex) when (ex is not CashfreeGatewayException)
        {
            throw ClassifyTransportException(ex, ct);
        }
    }

    public static async Task<CashfreeLink> GetOrCreateLinkAsync(HttpClient client, string reference,
        decimal amount, string purpose, object customer, string webhookUrl, CancellationToken ct, string? paymentMethods = null,
        DateTimeOffset? expiresAt = null)
    {
        var existing = await FindLinkAsync(client, reference, ct);
        if (existing != null)
            return existing;
        try
        {
            using var response = await client.PostAsJsonAsync("links", new
            {
                link_id = reference,
                link_amount = amount,
                link_currency = "INR",
                link_purpose = purpose,
                link_partial_payments = false,
                link_expiry_time = expiresAt,
                customer_details = customer,
                link_meta = new { notify_url = webhookUrl, payment_methods = paymentMethods ?? "" },
                link_notify = new { send_email = false, send_sms = false },
                link_auto_reminders = false
            }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }, ct);
            if (!response.IsSuccessStatusCode)
            {
                existing = await FindLinkAsync(client, reference, ct);
                if (existing != null)
                    return existing;
                await ThrowForFailedResponseAsync(response, ct);
            }
            return await response.Content.ReadFromJsonAsync<CashfreeLink>(ct)
                ?? throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Cashfree returned an empty link.");
        }
        catch (Exception ex) when (ex is not CashfreeGatewayException)
        {
            throw ClassifyTransportException(ex, ct);
        }
    }

    public string? WebhookUrl(string path) =>
        Uri.TryCreate(_config["PaymentGateway:PublicApiBaseUrl"], UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
            ? uri.AbsoluteUri.TrimEnd('/') + path : null;
}

public sealed record CashfreeLink(
    [property: JsonPropertyName("link_id")] string Id,
    [property: JsonPropertyName("link_currency")] string Currency,
    [property: JsonPropertyName("link_status")] string Status,
    [property: JsonPropertyName("link_amount")] decimal Amount,
    [property: JsonPropertyName("link_amount_paid")] decimal AmountPaid,
    [property: JsonPropertyName("link_url")] string Url,
    [property: JsonPropertyName("link_qrcode")] string? QrCode,
    [property: JsonPropertyName("link_expiry_time")] DateTimeOffset? ExpiresAt)
{
    public bool Matches(string reference, decimal amount) =>
        Id == reference && Currency == "INR" && Amount == amount;

    public bool IsPaid => Status == "PAID" && AmountPaid == Amount;
}
