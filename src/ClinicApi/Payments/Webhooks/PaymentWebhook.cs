using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClinicApi.Payments;

public sealed record ProviderWebhookEvent(
    string EventId,
    string Type,
    bool Livemode,
    string? ProviderSessionId,
    string? ProviderPaymentId,
    string? ProviderRefundId,
    long? AmountCentavos,
    string? Currency,
    string? RefundStatus);

public static class ProviderWebhookEventTypes
{
    public const string PaymentPaid = "payment.paid";
    public const string RefundUpdated = "refund.updated";
}

public sealed class PaymentWebhookException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Stripe raw-body HMAC-SHA256 signature verification and safe event parsing.</summary>
public static class PaymentWebhookSignature
{
    public static string Sign(string secret, long timestamp, ReadOnlySpan<byte> rawBody)
    {
        var prefix = Encoding.UTF8.GetBytes($"{timestamp.ToString(CultureInfo.InvariantCulture)}.");
        var signed = new byte[prefix.Length + rawBody.Length];
        prefix.CopyTo(signed, 0);
        rawBody.CopyTo(signed.AsSpan(prefix.Length));
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexStringLower(hmac.ComputeHash(signed));
    }

    public static string Header(string secret, long timestamp, ReadOnlySpan<byte> rawBody) =>
        $"t={timestamp},v1={Sign(secret, timestamp, rawBody)}";

    public static bool TryParseHeader(
        string header,
        out long timestamp,
        out IReadOnlyList<string> signatures)
    {
        timestamp = 0;
        var found = new List<string>();
        signatures = found;
        if (string.IsNullOrWhiteSpace(header))
            return false;

        var foundTimestamp = false;
        foreach (var part in header.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0)
                return false;
            var key = part[..separator].Trim();
            var value = part[(separator + 1)..].Trim();
            switch (key)
            {
                case "t":
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out timestamp))
                        return false;
                    foundTimestamp = true;
                    break;
                case "v1":
                    if (string.IsNullOrWhiteSpace(value))
                        return false;
                    found.Add(value);
                    break;
            }
        }

        return foundTimestamp && found.Count > 0;
    }

    public static bool Verify(
        ReadOnlySpan<byte> rawBody,
        string header,
        string secret,
        string? previousSecret,
        DateTimeOffset? previousSecretExpiresAtUtc,
        DateTimeOffset nowUtc,
        int toleranceSeconds)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return false;
        if (!TryParseHeader(header, out var timestamp, out var signatures))
            return false;
        if (toleranceSeconds < 0)
            return false;

        var eventTime = DateTimeOffset.FromUnixTimeSeconds(timestamp);
        if (Math.Abs((nowUtc - eventTime).TotalSeconds) > toleranceSeconds)
            return false;

        if (MatchesAny(signatures, secret, timestamp, rawBody))
            return true;
        if (string.IsNullOrWhiteSpace(previousSecret))
            return false;
        if (previousSecretExpiresAtUtc is { } expires && expires < nowUtc)
            return false;
        return MatchesAny(signatures, previousSecret, timestamp, rawBody);
    }

    private static bool MatchesAny(
        IReadOnlyList<string> provided,
        string secret,
        long timestamp,
        ReadOnlySpan<byte> rawBody)
    {
        var computed = Encoding.UTF8.GetBytes(Sign(secret, timestamp, rawBody));
        foreach (var signature in provided)
        {
            var candidate = Encoding.UTF8.GetBytes(signature.Trim().ToLowerInvariant());
            if (candidate.Length == computed.Length
                && CryptographicOperations.FixedTimeEquals(candidate, computed))
            {
                return true;
            }
        }

        return false;
    }
}

public static class PaymentWebhookVerifier
{
    public static ProviderWebhookEvent VerifyAndParse(
        byte[] rawBody,
        string signatureHeader,
        PaymentsOptions options,
        DateTimeOffset nowUtc)
    {
        if (!PaymentWebhookSignature.Verify(
                rawBody,
                signatureHeader,
                options.WebhookSecret,
                options.WebhookPreviousSecret,
                ParsePreviousExpiry(options),
                nowUtc,
                options.WebhookTimestampToleranceSeconds))
        {
            throw new PaymentWebhookException(
                "invalid_webhook_signature",
                "The webhook signature is missing, invalid, or stale.");
        }

        var webhook = Parse(rawBody);
        if (webhook.Livemode != options.WebhookLivemode)
        {
            throw new PaymentWebhookException(
                "webhook_livemode_mismatch",
                "The webhook livemode does not match this service's payment mode.");
        }

        return webhook;
    }

    public static DateTimeOffset? ParsePreviousExpiry(PaymentsOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.WebhookPreviousSecretExpiresAtUtc))
            return null;
        if (!DateTimeOffset.TryParse(
                options.WebhookPreviousSecretExpiresAtUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var expires))
        {
            throw new InvalidOperationException(
                "Payments:WebhookPreviousSecretExpiresAtUtc must be an ISO 8601 timestamp.");
        }

        return expires;
    }

    public static ProviderWebhookEvent Parse(byte[] rawBody)
    {
        try
        {
            using var document = JsonDocument.Parse(rawBody);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw InvalidPayload();
            var eventId = root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(eventId))
                throw InvalidPayload();
            var type = root.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                ? typeElement.GetString() ?? ""
                : "";
            if (string.IsNullOrWhiteSpace(type))
                throw InvalidPayload();
            if (!root.TryGetProperty("livemode", out var livemodeElement) ||
                livemodeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw InvalidPayload();
            }

            var livemode = livemodeElement.GetBoolean();
            if (!root.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("object", out var resource) ||
                resource.ValueKind != JsonValueKind.Object)
            {
                throw InvalidPayload();
            }

            if (type is "checkout.session.completed" or "checkout.session.async_payment_succeeded")
            {
                var paymentStatus = resource.TryGetProperty("payment_status", out var statusElement)
                    ? statusElement.GetString()
                    : null;
                if (!string.Equals(paymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
                    return new ProviderWebhookEvent(eventId, type, livemode, null, null, null, null, null, null);
                return ParseCheckoutSessionPaid(eventId, livemode, resource);
            }

            if (type is "refund.created" or "refund.updated" or "refund.failed")
                return ParseRefund(eventId, livemode, resource);

            return new ProviderWebhookEvent(eventId, type, livemode, null, null, null, null, null, null);
        }
        catch (JsonException)
        {
            throw InvalidPayload();
        }
    }

    private static ProviderWebhookEvent ParseCheckoutSessionPaid(
        string eventId, bool livemode, JsonElement session)
    {
        var sessionId = session.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        var paymentIntent = session.TryGetProperty("payment_intent", out var intentElement) &&
            intentElement.ValueKind == JsonValueKind.String
                ? intentElement.GetString()
                : null;
        var amount = session.TryGetProperty("amount_total", out var amountElement) &&
            amountElement.ValueKind == JsonValueKind.Number &&
            amountElement.TryGetInt64(out var parsedAmount)
                ? parsedAmount
                : (long?)null;
        var currency = session.TryGetProperty("currency", out var currencyElement) &&
            currencyElement.ValueKind == JsonValueKind.String
                ? currencyElement.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(sessionId) ||
            string.IsNullOrWhiteSpace(paymentIntent) ||
            amount is null or <= 0 ||
            string.IsNullOrWhiteSpace(currency))
        {
            throw InvalidPayload();
        }

        return new ProviderWebhookEvent(
            eventId,
            ProviderWebhookEventTypes.PaymentPaid,
            livemode,
            sessionId,
            paymentIntent,
            null,
            amount,
            currency.ToUpperInvariant(),
            null);
    }

    private static ProviderWebhookEvent ParseRefund(
        string eventId, bool livemode, JsonElement refund)
    {
        var refundId = refund.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        var paymentIntent = refund.TryGetProperty("payment_intent", out var intentElement) &&
            intentElement.ValueKind == JsonValueKind.String
                ? intentElement.GetString()
                : null;
        var amount = refund.TryGetProperty("amount", out var amountElement) &&
            amountElement.ValueKind == JsonValueKind.Number &&
            amountElement.TryGetInt64(out var parsedAmount)
                ? parsedAmount
                : (long?)null;
        var currency = refund.TryGetProperty("currency", out var currencyElement) &&
            currencyElement.ValueKind == JsonValueKind.String
                ? currencyElement.GetString()
                : null;
        var status = refund.TryGetProperty("status", out var statusElement) &&
            statusElement.ValueKind == JsonValueKind.String
                ? statusElement.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(refundId) ||
            string.IsNullOrWhiteSpace(paymentIntent) ||
            amount is null or <= 0 ||
            string.IsNullOrWhiteSpace(currency) ||
            string.IsNullOrWhiteSpace(status))
        {
            throw InvalidPayload();
        }

        return new ProviderWebhookEvent(
            eventId,
            ProviderWebhookEventTypes.RefundUpdated,
            livemode,
            null,
            paymentIntent,
            refundId,
            amount,
            currency.ToUpperInvariant(),
            status);
    }

    private static PaymentWebhookException InvalidPayload() =>
        new("invalid_webhook_payload", "The webhook payload could not be parsed.");
}
