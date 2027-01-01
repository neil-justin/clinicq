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

public static class MayaWebhookKeys
{
    private const string SandboxKey1 = """
        -----BEGIN PUBLIC KEY-----
        MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAjNkSX6p+goDPaPAYuTzT
        zKTCBeLhh8FkPMbZxDKTUxF93dOwiC7jsdx7KyopupeLosiVlbs+gpAJ7XBQP/Ex
        giyzXC9TljpyvkUQfyRPMAMKq+BzxdUliTl6hgrLBsH28CP5FuPHCsfxDXe7mDtv
        9H4mP3SKO0HfkZ45tudxD9CWbwWKF0lU9LRbLlJ0y7KEaK7Rv9fI1Dp/KPT+9pls
        tU+CPNKaxJjGRKGuxW2AOCabSD0cTZNXki+K51mNoma7Mj1HMhnsR68FGJvCqk1q
        Wsr3q8+EUMVPBMX+5nKATfZYGvxg4ytzT8pnEVeWl6phYKviB9aVVwurh1gDJB4r
        lQIDAQAB
        -----END PUBLIC KEY-----
        """;

    private const string SandboxKey2 = """
        -----BEGIN PUBLIC KEY-----
        MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAp14gezqq4dGWu7EZ7BHx
        8wD3y1hqxwQR7UYPXtXJP+WngN4wqwatjsnQaRGnmdPRG8VEzUzw9PlR7t7P24uW
        +J08xBrtTVouD2MKglcIcy13rt1XL79zr/LIAFMFI6f4O8/OQi1xsGsZ6xarD+wl
        OQKG4W66I3yp2jNAbge25eSPuo0BNqPWvebMcIYJu4f3Fxu1eDgeM6zCEqLc6+jX
        cNTP/zFHCvQaiIlLOqfgXDRPBcHPPZ2qcB99UVPAHXBKsKdtBB2w2qT2l99MlTAB
        iRy+IKtVQcQyRP7T8blegO25x35G2CZ3VCKPkmUen3eXQ4+r5fVlzEIBSfNvBwT9
        jQIDAQAB
        -----END PUBLIC KEY-----
        """;

    public static List<string> Sandbox() => [SandboxKey1, SandboxKey2];
}

public sealed class PaymentWebhookException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Maya raw-body RSA-SHA256 webhook verification and safe event parsing.</summary>
public static class PaymentWebhookSignature
{
    public static string BuildSignedPayload(byte[] rawBody, string nonce)
    {
        using var document = JsonDocument.Parse(rawBody);
        var pairs = new List<string>();
        AppendFlattened(document.RootElement, "", pairs);
        pairs.Sort(StringComparer.Ordinal);
        return $"{string.Join('&', pairs)}&nonce={nonce}";
    }

    public static bool TryParseHeader(
        string header,
        out string nonce,
        out string signatureHex)
    {
        nonce = "";
        signatureHex = "";
        if (string.IsNullOrWhiteSpace(header))
            return false;

        foreach (var part in header.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0)
                return false;
            var key = part[..separator].Trim();
            var value = part[(separator + 1)..].Trim();
            if (key == "nonce")
                nonce = value;
            else if (key == "v1")
                signatureHex = value;
        }

        return !string.IsNullOrWhiteSpace(nonce) && !string.IsNullOrWhiteSpace(signatureHex);
    }

    public static bool Verify(
        byte[] rawBody,
        string header,
        string timestampHeader,
        IReadOnlyList<string> publicKeys,
        DateTimeOffset nowUtc,
        int toleranceSeconds)
    {
        if (publicKeys.Count == 0 || toleranceSeconds < 0)
            return false;
        if (!TryParseHeader(header, out var nonce, out var signatureHex))
            return false;
        if (!long.TryParse(
                timestampHeader,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var timestampMs))
        {
            return false;
        }

        var difference = Math.Abs(nowUtc.ToUnixTimeMilliseconds() - timestampMs);
        if (difference > toleranceSeconds * 1000L)
            return false;

        string signedPayload;
        try
        {
            signedPayload = BuildSignedPayload(rawBody, nonce);
        }
        catch (JsonException)
        {
            return false;
        }

        byte[] signature;
        try
        {
            signature = Convert.FromHexString(signatureHex);
        }
        catch (FormatException)
        {
            return false;
        }

        var signedBytes = Encoding.UTF8.GetBytes(signedPayload);
        foreach (var publicKey in publicKeys)
        {
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(publicKey);
                if (rsa.VerifyData(
                        signedBytes,
                        signature,
                        HashAlgorithmName.SHA256,
                        RSASignaturePadding.Pkcs1))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
            }
        }

        return false;
    }

    private static void AppendFlattened(JsonElement value, string key, List<string> pairs)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.String:
                var text = value.GetString();
                if (!string.IsNullOrEmpty(text))
                    pairs.Add($"{key}={text}");
                return;
            case JsonValueKind.True:
                pairs.Add($"{key}=true");
                return;
            case JsonValueKind.False:
                pairs.Add($"{key}=false");
                return;
            case JsonValueKind.Number:
                pairs.Add($"{key}={value.GetRawText()}");
                return;
            case JsonValueKind.Array:
                if (value.GetArrayLength() == 0)
                    return;
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    AppendFlattened(item, $"{key}.{index}", pairs);
                    index++;
                }
                return;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    var fullKey = string.IsNullOrEmpty(key) ? property.Name : $"{key}.{property.Name}";
                    AppendFlattened(property.Value, fullKey, pairs);
                }
                return;
        }
    }
}

public static class PaymentWebhookVerifier
{
    public static ProviderWebhookEvent VerifyAndParse(
        byte[] rawBody,
        string signatureHeader,
        string timestampHeader,
        PaymentsOptions options,
        DateTimeOffset nowUtc)
    {
        if (!PaymentWebhookSignature.Verify(
                rawBody,
                signatureHeader,
                timestampHeader,
                options.WebhookPublicKeys,
                nowUtc,
                options.WebhookTimestampToleranceSeconds))
        {
            throw new PaymentWebhookException(
                "invalid_webhook_signature",
                "The webhook signature is missing, invalid, or stale.");
        }

        return Parse(rawBody);
    }

    public static ProviderWebhookEvent Parse(byte[] rawBody)
    {
        try
        {
            using var document = JsonDocument.Parse(rawBody);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw InvalidPayload();
            var eventId = root.TryGetProperty("id", out var idElement) &&
                idElement.ValueKind == JsonValueKind.String
                    ? idElement.GetString()
                    : null;
            if (string.IsNullOrWhiteSpace(eventId))
                throw InvalidPayload();

            if (root.TryGetProperty("refundId", out _))
                return ParseRefund(eventId, root);

            var status = root.TryGetProperty("paymentStatus", out var paymentStatus) &&
                paymentStatus.ValueKind == JsonValueKind.String
                    ? paymentStatus.GetString()
                    : root.TryGetProperty("status", out var statusElement) &&
                        statusElement.ValueKind == JsonValueKind.String
                            ? statusElement.GetString()
                            : null;
            if (string.IsNullOrWhiteSpace(status))
                throw InvalidPayload();

            if (status is "PAYMENT_SUCCESS" or "CAPTURED")
            {
                var amount = TryParseAmountCentavos(root, "amount");
                var currency = root.TryGetProperty("currency", out var currencyElement) &&
                    currencyElement.ValueKind == JsonValueKind.String
                        ? currencyElement.GetString()
                        : null;
                if (amount is null or <= 0 || string.IsNullOrWhiteSpace(currency))
                    throw InvalidPayload();
                return new ProviderWebhookEvent(
                    eventId,
                    ProviderWebhookEventTypes.PaymentPaid,
                    false,
                    eventId,
                    eventId,
                    null,
                    amount,
                    currency.ToUpperInvariant(),
                    null);
            }

            return new ProviderWebhookEvent(eventId, status, false, null, null, null, null, null, null);
        }
        catch (JsonException)
        {
            throw InvalidPayload();
        }
    }

    private static ProviderWebhookEvent ParseRefund(string eventId, JsonElement root)
    {
        var refundId = root.TryGetProperty("refundId", out var refundElement) &&
            refundElement.ValueKind == JsonValueKind.String
                ? refundElement.GetString()
                : null;
        var paymentId = root.TryGetProperty("paymentId", out var paymentElement) &&
            paymentElement.ValueKind == JsonValueKind.String
                ? paymentElement.GetString()
                : null;
        var amount = root.TryGetProperty("amountCentavos", out var amountElement) &&
            amountElement.ValueKind == JsonValueKind.Number &&
            amountElement.TryGetInt64(out var parsedAmount)
                ? parsedAmount
                : (long?)null;
        var currency = root.TryGetProperty("currency", out var currencyElement) &&
            currencyElement.ValueKind == JsonValueKind.String
                ? currencyElement.GetString()
                : null;
        var status = root.TryGetProperty("status", out var statusElement) &&
            statusElement.ValueKind == JsonValueKind.String
                ? statusElement.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(refundId) ||
            string.IsNullOrWhiteSpace(paymentId) ||
            amount is null or <= 0 ||
            string.IsNullOrWhiteSpace(currency) ||
            string.IsNullOrWhiteSpace(status))
        {
            throw InvalidPayload();
        }

        return new ProviderWebhookEvent(
            eventId,
            ProviderWebhookEventTypes.RefundUpdated,
            false,
            null,
            paymentId,
            refundId,
            amount,
            currency.ToUpperInvariant(),
            status);
    }

    private static long? TryParseAmountCentavos(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var element))
            return null;
        decimal value;
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (!element.TryGetDecimal(out value))
                return null;
        }
        else if (element.ValueKind == JsonValueKind.String)
        {
            if (!decimal.TryParse(
                    element.GetString(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out value))
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        return decimal.ToInt64(decimal.Round(value * 100m, 0, MidpointRounding.AwayFromZero));
    }

    private static PaymentWebhookException InvalidPayload() =>
        new("invalid_webhook_payload", "The webhook payload could not be parsed.");
}
