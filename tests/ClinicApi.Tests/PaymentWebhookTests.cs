using System.Text;
using System.Text.Json;
using ClinicApi.Payments;

namespace ClinicApi.Tests;

public class PaymentWebhookTests
{
    private const string Secret = "whsec_test_secret";

    [Fact]
    public void SignedTestEvent_IsAcceptedAndParsed()
    {
        var body = PaidPayload("evt_1", "cs_1", "pay_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now);

        Assert.Equal("evt_1", parsed.EventId);
        Assert.Equal("checkout_session.payment.paid", parsed.Type);
        Assert.False(parsed.Livemode);
        Assert.Equal("cs_1", parsed.ProviderSessionId);
        Assert.Equal("pay_1", parsed.ProviderPaymentId);
        Assert.Equal(50000, parsed.AmountCentavos);
        Assert.Equal("PHP", parsed.Currency);
    }

    [Fact]
    public void StaleSignature_IsRejected()
    {
        var body = PaidPayload("evt_stale", "cs_1", "pay_1", 50000, livemode: false);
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
        var body = PaidPayload("evt_tamper", "cs_1", "pay_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);
        var tampered = PaidPayload("evt_tamper", "cs_1", "pay_1", 100, livemode: false);

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(tampered, header, Options(), now));

        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void LiveModeEvent_IsRejectedWhenServiceRunsInTestMode()
    {
        var body = PaidPayload("evt_live", "cs_1", "pay_1", 50000, livemode: true);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body, livemode: false);

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now));

        Assert.Equal("webhook_livemode_mismatch", error.Code);
    }

    [Fact]
    public void LiveModeSignature_IsRejectedWhenTestSignatureExpected()
    {
        var body = PaidPayload("evt_live_sig", "cs_1", "pay_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body, livemode: true);

        var error = Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now));

        Assert.Equal("invalid_webhook_signature", error.Code);
    }

    [Fact]
    public void PreviousSecret_IsAcceptedUntilExpiry()
    {
        var body = PaidPayload("evt_rotate", "cs_1", "pay_1", 50000, livemode: false);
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
        var body = RefundPayload("evt_refund", "ref_1", "pay_1", 10000, "succeeded", livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var header = PaymentWebhookSignature.Header(Secret, now.ToUnixTimeSeconds(), body);

        var parsed = PaymentWebhookVerifier.VerifyAndParse(body, header, Options(), now);

        Assert.Equal("payment.refund.updated", parsed.Type);
        Assert.Equal("pay_1", parsed.ProviderPaymentId);
        Assert.Equal("ref_1", parsed.ProviderRefundId);
        Assert.Equal(10000, parsed.AmountCentavos);
        Assert.Equal("succeeded", parsed.RefundStatus);
    }

    [Fact]
    public void MissingOrMalformedSignature_IsRejected()
    {
        var body = PaidPayload("evt_bad", "cs_1", "pay_1", 50000, livemode: false);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "", Options(), now));
        Assert.Throws<PaymentWebhookException>(() =>
            PaymentWebhookVerifier.VerifyAndParse(body, "t=abc,te=bad,li=", Options(), now));
    }

    private static PaymentsOptions Options() =>
        new()
        {
            WebhookSecret = Secret,
            WebhookLivemode = false,
            WebhookTimestampToleranceSeconds = 300,
        };

    private static byte[] PaidPayload(
        string eventId, string sessionId, string paymentId, long amount, bool livemode, string currency = "PHP") =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = new
            {
                id = eventId,
                type = "event",
                attributes = new
                {
                    type = "checkout_session.payment.paid",
                    livemode,
                    created_at = 1700000000,
                    data = new
                    {
                        id = sessionId,
                        type = "checkout_session",
                        attributes = new
                        {
                            payments = new object[]
                            {
                                new
                                {
                                    id = paymentId,
                                    type = "payment",
                                    attributes = new { amount, currency, status = "paid" },
                                },
                            },
                        },
                    },
                },
            },
        });

    private static byte[] RefundPayload(
        string eventId, string refundId, string paymentId, long amount, string status, bool livemode) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = new
            {
                id = eventId,
                type = "event",
                attributes = new
                {
                    type = "payment.refund.updated",
                    livemode,
                    created_at = 1700000000,
                    data = new
                    {
                        id = refundId,
                        type = "refund",
                        attributes = new
                        {
                            payment_id = paymentId,
                            amount,
                            currency = "PHP",
                            status,
                        },
                    },
                },
            },
        });
}
