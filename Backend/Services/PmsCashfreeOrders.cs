using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AuthDemo.Services;

public static class PmsCashfreeOrders
{
    public sealed record Order(
        [property: JsonPropertyName("order_id")] string Id,
        [property: JsonPropertyName("order_status")] string Status,
        [property: JsonPropertyName("order_currency")] string Currency,
        [property: JsonPropertyName("order_amount")] decimal Amount,
        [property: JsonPropertyName("order_expiry_time")] DateTimeOffset? ExpiresAt,
        [property: JsonPropertyName("payment_session_id")] string? SessionId)
    {
        public bool Matches(string id, decimal amount) => Id == id && Currency == "INR" && Amount == amount;
    }

    public sealed record Qr(string PaymentId, string Image);

    public sealed record ConfirmedPayment(
        string PaymentId,
        decimal Amount,
        string Currency,
        string? Method,
        DateTimeOffset? PaidAt);

    public static async Task<ConfirmedPayment?> FindSuccessfulPaymentAsync(
        HttpClient client,
        string orderId,
        CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync($"orders/{Uri.EscapeDataString(orderId)}/payments", ct);
            if (!response.IsSuccessStatusCode)
                return null;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var status = item.TryGetProperty("payment_status", out var st) ? st.GetString() : null;
                if (!string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
                    continue;

                var paymentId = item.TryGetProperty("cf_payment_id", out var pid)
                    ? (pid.ValueKind == JsonValueKind.Number ? pid.GetRawText() : pid.GetString())
                    : null;
                if (string.IsNullOrWhiteSpace(paymentId))
                    continue;

                var amount = item.TryGetProperty("payment_amount", out var amt) && amt.TryGetDecimal(out var d) ? d : 0m;
                var currency = item.TryGetProperty("payment_currency", out var cur) ? (cur.GetString() ?? "INR") : "INR";
                var method = item.TryGetProperty("payment_group", out var grp) ? grp.GetString() : null;
                DateTimeOffset? paidAt = item.TryGetProperty("payment_time", out var pt) && pt.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(pt.GetString(), out var dto)
                    ? dto
                    : null;

                return new ConfirmedPayment(paymentId, amount, currency, method, paidAt);
            }
        }
        catch
        {
            // Fall back to order-level snapshot if /payments is unavailable.
        }
        return null;
    }

    public static async Task<Order?> FindAsync(HttpClient client, string id, CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync($"orders/{Uri.EscapeDataString(id)}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode)
                await PmsCashfreeSupport.ThrowForFailedResponseAsync(response, ct);
            return await response.Content.ReadFromJsonAsync<Order>(ct)
                ?? throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Missing Cashfree order.");
        }
        catch (Exception ex) when (ex is not CashfreeGatewayException)
        {
            throw PmsCashfreeSupport.ClassifyTransportException(ex, ct);
        }
    }

    public static async Task<Order> GetOrCreateAsync(HttpClient client, string id, decimal amount, object customer,
        string webhook, DateTimeOffset expiry, CancellationToken ct)
    {
        var existing = await FindAsync(client, id, ct);
        if (existing != null) return existing;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "orders")
            {
                Content = JsonContent.Create(new
                {
                    order_id = id, order_amount = amount, order_currency = "INR",
                    customer_details = customer, order_expiry_time = expiry,
                    order_meta = new { notify_url = webhook, payment_methods = "upi" }
                })
            };
            message.Headers.Add("x-idempotency-key", Guid.ParseExact(id[6..], "N").ToString("D"));
            using var response = await client.SendAsync(message, ct);
            if (!response.IsSuccessStatusCode)
            {
                existing = await FindAsync(client, id, ct);
                if (existing != null) return existing;
                await PmsCashfreeSupport.ThrowForFailedResponseAsync(response, ct);
            }
            return await response.Content.ReadFromJsonAsync<Order>(ct)
                ?? throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Missing Cashfree order.");
        }
        catch (Exception ex) when (ex is not CashfreeGatewayException)
        {
            throw PmsCashfreeSupport.ClassifyTransportException(ex, ct);
        }
    }

    public static async Task<Qr> CreateQrAsync(HttpClient client, Order order, Guid idempotencyKey, string userAgent, CancellationToken ct)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "orders/sessions")
            {
                Content = JsonContent.Create(new
                {
                    payment_session_id = order.SessionId,
                    transaction_expiry_time = order.ExpiresAt,
                    payment_method = new { upi = new { channel = "qrcode" } }
                })
            };
            message.Headers.Add("x-idempotency-key", idempotencyKey.ToString("D"));
            message.Headers.Add("x-client-device", "desktop");
            message.Headers.Add("x-client-os", userAgent.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "windows"
                : userAgent.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) ? "macos"
                : userAgent.Contains("Linux", StringComparison.OrdinalIgnoreCase) ? "linux" : "others");
            message.Headers.Add("x-client-browser", userAgent.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ? "edge"
                : userAgent.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) ? "chrome"
                : userAgent.Contains("Firefox/", StringComparison.OrdinalIgnoreCase) ? "firefox"
                : userAgent.Contains("Safari/", StringComparison.OrdinalIgnoreCase) ? "safari" : "others");

            using var response = await client.SendAsync(message, ct);
            if (!response.IsSuccessStatusCode)
                await PmsCashfreeSupport.ThrowForFailedResponseAsync(response, ct);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            var root = document.RootElement;
            if (root.GetProperty("channel").GetString() != "qrcode" ||
                !root.GetProperty("payment_amount").TryGetDecimal(out var amount) || amount != order.Amount)
                throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Cashfree QR channel or amount mismatch.");
            var image = root.GetProperty("data").GetProperty("payload").GetProperty("qrcode").GetString();
            const string pngPrefix = "data:image/png;base64,";
            if (image == null || !image.StartsWith(pngPrefix, StringComparison.Ordinal) || image.Length > 256_000)
                throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Invalid Cashfree QR image.");
            var bytes = Convert.FromBase64String(image[pngPrefix.Length..]);
            if (!bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Invalid Cashfree QR image.");
            var paymentId = root.GetProperty("cf_payment_id").ToString();
            if (string.IsNullOrEmpty(paymentId))
                throw new CashfreeGatewayException(CashfreeGatewayErrorCode.ResponseInvalid, "Missing Cashfree payment reference.");
            return new Qr(paymentId, image);
        }
        catch (Exception ex) when (ex is not CashfreeGatewayException)
        {
            throw PmsCashfreeSupport.ClassifyTransportException(ex, ct);
        }
    }

    public static string? ReadSuccessfulOrderEvent(JsonElement root)
    {
        if (root.GetProperty("type").GetString() != "PAYMENT_SUCCESS_WEBHOOK") return null;
        var data = root.GetProperty("data");
        return data.GetProperty("payment").GetProperty("payment_status").GetString() == "SUCCESS"
            ? data.GetProperty("order").GetProperty("order_id").GetString() : null;
    }

    public static string? ReadOrderWebhookReference(JsonElement root)
    {
        var type = root.GetProperty("type").GetString();
        if (type is not ("PAYMENT_SUCCESS_WEBHOOK" or "PAYMENT_FAILED_WEBHOOK" or "PAYMENT_USER_DROPPED_WEBHOOK"))
            return null;
        var data = root.GetProperty("data");
        if (type == "PAYMENT_SUCCESS_WEBHOOK" &&
            data.GetProperty("payment").GetProperty("payment_status").GetString() != "SUCCESS")
            return null;
        return data.GetProperty("order").GetProperty("order_id").GetString();
    }
}
