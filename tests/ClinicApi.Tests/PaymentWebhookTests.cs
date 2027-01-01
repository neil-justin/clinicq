using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClinicApi.Payments;

namespace ClinicApi.Tests;

public class PaymentWebhookTests
{
    private static readonly RSA WebhookSigner = RSA.Create(2048);

    [Fact]
    public void SignedPaymentSuccess_IsAcceptedAndParsed()
    {
        var body = PaidPayload("pay_1", 500.00m, "php");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var (signature, timestamp) = Sign(body, now);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(
            body, signature, timestamp, Options(), now);

        Assert.Equal("pay_1", parsed.EventId);
        Assert.Equal(ProviderWebhookEventTypes.PaymentPaid, parsed.Type);
        Assert.Equal("pay_1", parsed.ProviderSessionId);
        Assert.Equal("pay_1", parsed.ProviderPaymentId);
        Assert.Equal(50000, parsed.AmountCentavos);
        Assert.Equal("PHP", parsed.Currency);
    }

    [Fact]
    public void StaleTimestamp_IsRejected()
    {
        var body = PaidPayload("pay_stale", 500.00m, "php");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var (signature, timestamp) = Sign(body, now.AddMinutes(-10));

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, signature, timestamp, Options(), now));

        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void TamperedBody_IsRejected()
    {
        var body = PaidPayload("pay_tamper", 500.00m, "php");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var (signature, timestamp) = Sign(body, now);
        var tampered = PaidPayload("pay_tamper", 1.00m, "php");

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(tampered, signature, timestamp, Options(), now));

        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void SecondPublicKey_IsAccepted()
    {
        var body = PaidPayload("pay_rotated", 500.00m, "php");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var (signature, timestamp) = Sign(body, now);
        using var other = RSA.Create(2048);
        var options = Options();
        options.WebhookPublicKeys = [other.ExportSubjectPublicKeyInfoPem(), WebhookSigner.ExportSubjectPublicKeyInfoPem()];

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, signature, timestamp, options, now);

        Assert.Equal("pay_rotated", parsed.EventId);
    }

    [Fact]
    public void SignatureFromDifferentKey_IsRejected()
    {
        var body = PaidPayload("pay_wrong_key", 500.00m, "php");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        using var other = RSA.Create(2048);
        var (signature, timestamp) = Sign(body, now, other);

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, signature, timestamp, Options(), now));

        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void NonSuccessPaymentStatus_IsNotTreatedAsPaid()
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "pay_failed",
            isPaid = false,
            status = "PAYMENT_FAILED",
            amount = "500.00",
            currency = "PHP",
        });
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var (signature, timestamp) = Sign(body, now);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, signature, timestamp, Options(), now);

        Assert.NotEqual(ProviderWebhookEventTypes.PaymentPaid, parsed.Type);
        Assert.Null(parsed.ProviderSessionId);
    }

    [Fact]
    public void RefundNotification_IsParsed()
    {
        var body = RefundPayload("evt_refund", "ref_1", "pay_1", 10000, "succeeded");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var (signature, timestamp) = Sign(body, now);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, signature, timestamp, Options(), now);

        Assert.Equal(ProviderWebhookEventTypes.RefundUpdated, parsed.Type);
        Assert.Equal("pay_1", parsed.ProviderPaymentId);
        Assert.Equal("ref_1", parsed.ProviderRefundId);
        Assert.Equal(10000, parsed.AmountCentavos);
        Assert.Equal("PHP", parsed.Currency);
        Assert.Equal("succeeded", parsed.RefundStatus);
    }

    [Fact]
    public void MissingOrMalformedSignature_IsRejected()
    {
        var body = PaidPayload("pay_bad", 500.00m, "php");
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var (_, timestamp) = Sign(body, now);

        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "", timestamp, Options(), now));
        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "nonce=x", timestamp, Options(), now));
        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "nonce=x,v1=zz", timestamp, Options(), now));
        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "nonce=x,v1=00", "not-a-timestamp", Options(), now));
    }

    private static PaymentsOptions Options() =>
        new()
        {
            WebhookPublicKeys = [WebhookSigner.ExportSubjectPublicKeyInfoPem()],
            WebhookTimestampToleranceSeconds = 300,
        };

    private static (string Signature, string Timestamp) Sign(
        byte[] body,
        DateTimeOffset at,
        RSA? signer = null)
    {
        var nonce = "nonce_test_1";
        var payload = PaymentWebhookSignature.BuildSignedPayload(body, nonce);
        var signature = Convert.ToHexStringLower(
            (signer ?? WebhookSigner).SignData(
                Encoding.UTF8.GetBytes(payload),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1));
        return ($"nonce={nonce},v1={signature}", at.ToUnixTimeMilliseconds().ToString());
    }

    private static byte[] PaidPayload(string paymentId, decimal amount, string currency) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = paymentId,
            isPaid = true,
            status = "PAYMENT_SUCCESS",
            amount = amount.ToString("0.00"),
            currency,
            requestReferenceNumber = paymentId.Replace("-", ""),
        });

    private static byte[] RefundPayload(
        string eventId, string refundId, string paymentId, long amountCentavos, string status) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = eventId,
            refundId,
            paymentId,
            amountCentavos,
            currency = "php",
            status,
        });
}
