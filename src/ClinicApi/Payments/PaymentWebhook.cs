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

public sealed class PaymentWebhookException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>PayMongo raw-body HMAC-SHA256 signature and safe event parsing.</summary>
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

    public static string Header(string secret, long timestamp, ReadOnlySpan<byte> rawBody, bool livemode = false)
    {
        var signature = Sign(secret, timestamp, rawBody);
        return livemode
            ? $"t={timestamp},te=,li={signature}"
            : $"t={timestamp},te={signature},li=";
    }

    public static bool TryParseHeader(
        string header,
        out long timestamp,
        out string testSignature,
        out string liveSignature)
    {
        timestamp = 0;
        testSignature = "";
        liveSignature = "";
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
                case "te":
                    testSignature = value;
                    break;
                case "li":
                    liveSignature = value;
                    break;
                default:
                    return false;
            }
        }

        return foundTimestamp;
    }

    public static bool Verify(
        ReadOnlySpan<byte> rawBody,
        string header,
        string secret,
        string? previousSecret,
        DateTimeOffset? previousSecretExpiresAtUtc,
        bool expectedLivemode,
        DateTimeOffset nowUtc,
        int toleranceSeconds)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return false;
        if (!TryParseHeader(header, out var timestamp, out var testSignature, out var liveSignature))
            return false;
        if (toleranceSeconds < 0)
            return false;

        var eventTime = DateTimeOffset.FromUnixTimeSeconds(timestamp);
        if (Math.Abs((nowUtc - eventTime).TotalSeconds) > toleranceSeconds)
            return false;

        var provided = expectedLivemode ? liveSignature : testSignature;
        if (string.IsNullOrWhiteSpace(provided))
            return false;

        if (Matches(provided, secret, timestamp, rawBody))
            return true;
        if (string.IsNullOrWhiteSpace(previousSecret))
            return false;
        if (previousSecretExpiresAtUtc is { } expires && expires < nowUtc)
            return false;
        return Matches(provided, previousSecret, timestamp, rawBody);
    }

    private static bool Matches(string provided, string secret, long timestamp, ReadOnlySpan<byte> rawBody)
    {
        var computed = Encoding.UTF8.GetBytes(Sign(secret, timestamp, rawBody));
        var candidate = Encoding.UTF8.GetBytes(provided.Trim().ToLowerInvariant());
        return candidate.Length == computed.Length
            && CryptographicOperations.FixedTimeEquals(candidate, computed);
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
                options.WebhookLivemode,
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
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                throw InvalidPayload();
            var eventId = data.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(eventId))
                throw InvalidPayload();
            if (!data.TryGetProperty("attributes", out var attributes) ||
                attributes.ValueKind != JsonValueKind.Object ||
                !attributes.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                throw InvalidPayload();
            }

            var type = typeElement.GetString() ?? "";
            if (!attributes.TryGetProperty("livemode", out var livemodeElement) ||
                livemodeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw InvalidPayload();
            }

            var livemode = livemodeElement.GetBoolean();
            if (!attributes.TryGetProperty("data", out var resource) ||
                resource.ValueKind != JsonValueKind.Object)
            {
                return new ProviderWebhookEvent(eventId, type, livemode, null, null, null, null, null, null);
            }

            if (type == "checkout_session.payment.paid")
                return ParseCheckoutSessionPaid(eventId, type, livemode, resource);
            if (type == "payment.refund.updated")
                return ParseRefund(eventId, type, livemode, resource);

            return new ProviderWebhookEvent(eventId, type, livemode, null, null, null, null, null, null);
        }
        catch (JsonException)
        {
            throw InvalidPayload();
        }
    }

    private static ProviderWebhookEvent ParseCheckoutSessionPaid(
        string eventId, string type, bool livemode, JsonElement resource)
    {
        var sessionId = resource.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(sessionId) ||
            !resource.TryGetProperty("attributes", out var attributes) ||
            attributes.ValueKind != JsonValueKind.Object ||
            !attributes.TryGetProperty("payments", out var payments) ||
            payments.ValueKind != JsonValueKind.Array)
        {
            throw InvalidPayload();
        }

        foreach (var payment in payments.EnumerateArray())
        {
            if (payment.ValueKind != JsonValueKind.Object ||
                !payment.TryGetProperty("attributes", out var paymentAttributes) ||
                paymentAttributes.ValueKind != JsonValueKind.Object ||
                !paymentAttributes.TryGetProperty("status", out var statusElement) ||
                !string.Equals(statusElement.GetString(), "paid", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var paymentId = payment.TryGetProperty("id", out var paymentIdElement)
                ? paymentIdElement.GetString()
                : null;
            var amount = paymentAttributes.TryGetProperty("amount", out var amountElement) &&
                amountElement.TryGetInt64(out var parsedAmount)
                    ? parsedAmount
                    : (long?)null;
            var currency = paymentAttributes.TryGetProperty("currency", out var currencyElement)
                ? currencyElement.GetString()
                : null;
            return new ProviderWebhookEvent(
                eventId,
                type,
                livemode,
                sessionId,
                paymentId,
                null,
                amount,
                currency,
                null);
        }

        throw InvalidPayload();
    }

    private static ProviderWebhookEvent ParseRefund(
        string eventId, string type, bool livemode, JsonElement resource)
    {
        var refundId = resource.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(refundId) ||
            !resource.TryGetProperty("attributes", out var attributes) ||
            attributes.ValueKind != JsonValueKind.Object)
        {
            throw InvalidPayload();
        }

        var paymentId = attributes.TryGetProperty("payment_id", out var paymentElement)
            ? paymentElement.GetString()
            : null;
        var amount = attributes.TryGetProperty("amount", out var amountElement) &&
            amountElement.TryGetInt64(out var parsedAmount)
                ? parsedAmount
                : (long?)null;
        var currency = attributes.TryGetProperty("currency", out var currencyElement)
            ? currencyElement.GetString()
            : null;
        var status = attributes.TryGetProperty("status", out var statusElement)
            ? statusElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(paymentId))
            throw InvalidPayload();
        return new ProviderWebhookEvent(
            eventId,
            type,
            livemode,
            null,
            paymentId,
            refundId,
            amount,
            currency,
            status);
    }

    private static PaymentWebhookException InvalidPayload() =>
        new("invalid_webhook_payload", "The webhook payload could not be parsed.");
}
