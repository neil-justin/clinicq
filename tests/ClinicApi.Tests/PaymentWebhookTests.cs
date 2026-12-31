using System.Text.Json;
using ClinicApi.Payments;

namespace ClinicApi.Tests;

public class PaymentWebhookTests
{
    private const string Secret = "whsec_test_secret";

    [Fact]
    public void SignedTestEvent_IsAcceptedAndParsed()
    {
        var body = PaidPayload("evt_1", "cs_1", "pi_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now);

        Assert.Equal("evt_1", parsed.EventId);
        Assert.Equal(ProviderWebhookEventTypes.PaymentPaid, parsed.Type);
        Assert.False(parsed.Livemode);
        Assert.Equal("cs_1", parsed.ProviderSessionId);
        Assert.Equal("pi_1", parsed.ProviderPaymentId);
        Assert.Equal(50000, parsed.AmountCentavos);
        Assert.Equal("PHP", parsed.Currency);
    }

    [Fact]
    public void StaleSignature_IsRejected()
    {
        var body = PaidPayload("evt_stale", "cs_1", "pi_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var oldTimestamp = now.AddMinutes(-10).ToUnixTimeSeconds();
        var header = PaymentWebhookSignature.Header(Secret, oldTimestamp, body);

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now));

        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void TamperedBody_IsRejected()
    {
        var body = PaidPayload("evt_tamper", "cs_1", "pi_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);
        var tampered = PaidPayload("evt_tamper", "cs_1", "pi_1", 100, livemode: false);

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(tampered, header, Options(), now));

        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void LiveModeEvent_IsRejectedWhenServiceRunsInTestMode()
    {
        var body = PaidPayload("evt_live", "cs_1", "pi_1", 50000, livemode: true);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now));

        Assert.Equal("webhook_livemode_mismatch", error.Code);
    }

    [Fact]
    public void MultipleSignatures_AnyValidV1IsAccepted()
    {
        var body = PaidPayload("evt_multi", "cs_1", "pi_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var timestamp = now.ToUnixTimeSeconds();
        var signature = PaymentWebhookSignature.Sign(Secret, timestamp, body);
        var header = $"t={timestamp},v1=deadbeef,v1={signature}";

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now);
        Assert.Equal("evt_multi", parsed.EventId);
    }

    [Fact]
    public void PreviousSecret_IsAcceptedUntilExpiry()
    {
        var body = PaidPayload("evt_rotate", "cs_1", "pi_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header("whsec_old", now.ToUnixTimeSeconds(), body);
        var rotating = Options();
        rotating.WebhookSecret = "whsec_new";
        rotating.WebhookPreviousSecret = "whsec_old";
        rotating.WebhookPreviousSecretExpiresAtUtc = now.AddHours(1).ToString("O");

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, header, rotating, now);
        Assert.Equal("evt_rotate", parsed.EventId);

        rotating.WebhookPreviousSecretExpiresAtUtc = now.AddSeconds(-1).ToString("O");
        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, header, rotating, now));
        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void RefundEvent_IsParsed()
    {
        var body = RefundPayload("evt_refund", "re_1", "pi_1", 10000, "succeeded", livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now);

        Assert.Equal(ProviderWebhookEventTypes.RefundUpdated, parsed.Type);
        Assert.Equal("pi_1", parsed.ProviderPaymentId);
        Assert.Equal("re_1", parsed.ProviderRefundId);
        Assert.Equal(10000, parsed.AmountCentavos);
        Assert.Equal("PHP", parsed.Currency);
        Assert.Equal("succeeded", parsed.RefundStatus);
    }

    [Fact]
    public void UnpaidCompletedSession_IsNotTreatedAsPaid()
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "evt_unpaid",
            type = "checkout.session.completed",
            livemode = false,
            data = new
            {
                @object = new
                {
                    id = "cs_unpaid",
                    payment_status = "unpaid",
                    payment_intent = "pi_unpaid",
                    amount_total = 50000,
                    currency = "php",
                },
            },
        });
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now);

        Assert.NotEqual(ProviderWebhookEventTypes.PaymentPaid, parsed.Type);
        Assert.Null(parsed.ProviderSessionId);
    }

    [Fact]
    public void MissingOrMalformedSignature_IsRejected()
    {
        var body = PaidPayload("evt_bad", "cs_1", "pi_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "", Options(), now));
        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "t=abc,v1=bad", Options(), now));
        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "t=12345", Options(), now));
    }

    private static PaymentsOptions Options() =>
        new()
        {
            WebhookSecret = Secret,
            WebhookLivemode = false,
            WebhookTimestampToleranceSeconds = 300,
        };

    private static byte[] PaidPayload(
        string eventId, string sessionId, string paymentId, long amount, bool livemode, string currency = "php") =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = eventId,
            type = "checkout.session.completed",
            livemode,
            data = new
            {
                @object = new
                {
                    id = sessionId,
                    payment_status = "paid",
                    payment_intent = paymentId,
                    amount_total = amount,
                    currency,
                },
            },
        });

    private static byte[] RefundPayload(
        string eventId, string refundId, string paymentId, long amount, string status, bool livemode) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = eventId,
            type = "refund.updated",
            livemode,
            data = new
            {
                @object = new
                {
                    id = refundId,
                    payment_intent = paymentId,
                    amount,
                    currency = "php",
                    status,
                },
            },
        });
}
