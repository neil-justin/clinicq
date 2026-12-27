using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Payments;
using ClinicApi.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ClinicApi.IntegrationTests;

public class PaymentWebhookApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public PaymentWebhookApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task SignedTestEvent_IsAccepted_DuplicateIgnored_AndOneLedgerRow()
    {
        var payment = await CreatePendingPaymentAsync();
        var body = PaidPayload("evt_paid_1", payment.SessionId, "pay_test_123", 50000);

        var first = await PostWebhookAsync(_factory.CreateClient(), body);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var stored = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId);
            Assert.Equal(PaymentStatus.Paid, stored.Status);
            Assert.Equal("pay_test_123", stored.ProviderPaymentId);
            Assert.NotNull(stored.PaidAtUtc);
            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == payment.PaymentId)
                .ToListAsync();
            Assert.Single(ledger);
            Assert.Equal(PaymentLedgerEntry.DepositPaidKind, ledger[0].Kind);
            Assert.Equal(50000, ledger[0].AmountCentavos);
            var audit = await db.AuditLogs.AsNoTracking()
                .SingleAsync(entry => entry.ResourceId == payment.PaymentId && entry.Action == "payment.paid");
            Assert.Equal("provider", audit.ActorRole);
            Assert.DoesNotContain("@example.test", audit.Details);
        }

        var duplicate = await PostWebhookAsync(_factory.CreateClient(), body);

        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(1, await db.PaymentWebhookEvents.CountAsync(record => record.EventId == "evt_paid_1"));
            Assert.Equal(1, await db.PaymentLedgerEntries.CountAsync(entry => entry.PaymentId == payment.PaymentId));
            Assert.Equal(1, await db.AuditLogs.CountAsync(entry =>
                entry.ResourceId == payment.PaymentId && entry.Action == "payment.paid"));
        }
    }

    [Fact]
    public async Task StaleBadOrLivemodeMismatchedSignature_IsRejected()
    {
        var payment = await CreatePendingPaymentAsync();
        var body = PaidPayload("evt_rejected", payment.SessionId, "pay_test_rejected", 50000);

        var stale = await PostWebhookAsync(
            _factory.CreateClient(), body, timestamp: DateTimeOffset.UtcNow.AddMinutes(-10));
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal("invalid_webhook_signature", await ProblemCode(stale));

        var tampered = PaidPayload("evt_rejected", payment.SessionId, "pay_test_rejected", 1);
        var tamperedResponse = await PostWebhookAsync(
            _factory.CreateClient(), tampered, signatureBody: body);
        Assert.Equal(HttpStatusCode.Unauthorized, tamperedResponse.StatusCode);
        Assert.Equal("invalid_webhook_signature", await ProblemCode(tamperedResponse));

        var liveBody = PaidPayload("evt_live", payment.SessionId, "pay_test_live", 50000, livemode: true);
        var live = await PostWebhookAsync(_factory.CreateClient(), liveBody);
        Assert.Equal(HttpStatusCode.BadRequest, live.StatusCode);
        Assert.Equal("webhook_livemode_mismatch", await ProblemCode(live));

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(
            PaymentStatus.Pending,
            (await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId)).Status);
        Assert.False(await db.PaymentLedgerEntries.AnyAsync(entry => entry.PaymentId == payment.PaymentId));
        Assert.False(await db.PaymentWebhookEvents.AnyAsync(record =>
            record.EventId == "evt_rejected" || record.EventId == "evt_live"));
    }

    [Fact]
    public async Task UnknownEventType_ReturnsOkWithoutSideEffects()
    {
        var payment = await CreatePendingPaymentAsync();
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = new
            {
                id = "evt_unknown_1",
                type = "event",
                attributes = new
                {
                    type = "some.unknown.event",
                    livemode = false,
                    created_at = 1700000000,
                    data = new { },
                },
            },
        });

        var response = await PostWebhookAsync(_factory.CreateClient(), body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.False(await db.PaymentWebhookEvents.AnyAsync(record => record.EventId == "evt_unknown_1"));
        Assert.Equal(
            PaymentStatus.Pending,
            (await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId)).Status);
    }

    [Fact]
    public async Task OutOfOrderPartialRefund_IsAppliedAfterPaidAndNotDuplicated()
    {
        var payment = await CreatePendingPaymentAsync();
        var refund = RefundPayload("evt_refund_1", "ref_1", "pay_test_out_of_order", 10000, "succeeded");
        var paid = PaidPayload("evt_paid_ooo", payment.SessionId, "pay_test_out_of_order", 50000);

        var earlyRefund = await PostWebhookAsync(_factory.CreateClient(), refund);

        Assert.Equal(HttpStatusCode.OK, earlyRefund.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var deferred = await db.PaymentWebhookEvents.AsNoTracking()
                .SingleAsync(record => record.EventId == "evt_refund_1");
            Assert.Null(deferred.ProcessedAtUtc);
            Assert.Null(deferred.DeadLetteredAtUtc);
            Assert.Equal(
                PaymentStatus.Pending,
                (await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId)).Status);
        }

        var paidResponse = await PostWebhookAsync(_factory.CreateClient(), paid);

        Assert.Equal(HttpStatusCode.OK, paidResponse.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var stored = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId);
            Assert.Equal(PaymentStatus.PartiallyRefunded, stored.Status);
            Assert.Equal(10000, stored.RefundedCentavos);
            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == payment.PaymentId)
                .OrderBy(entry => entry.OccurredAtUtc)
                .ToListAsync();
            Assert.Equal(2, ledger.Count);
            Assert.Equal(40000, ledger.Sum(entry => entry.AmountCentavos));
            Assert.Equal(PaymentLedgerEntry.RefundKind, ledger[1].Kind);
            Assert.Equal("ref_1", ledger[1].ProviderReference);
            Assert.Equal(0, await db.PaymentWebhookEvents.CountAsync(record =>
                record.ProcessedAtUtc == null && record.DeadLetteredAtUtc == null));
        }

        var replayedRefund = RefundPayload(
            "evt_refund_duplicate_ref", "ref_1", "pay_test_out_of_order", 10000, "succeeded");
        var duplicateRefund = await PostWebhookAsync(_factory.CreateClient(), replayedRefund);

        Assert.Equal(HttpStatusCode.OK, duplicateRefund.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(2, await db.PaymentLedgerEntries.CountAsync(entry => entry.PaymentId == payment.PaymentId));
            var stored = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId);
            Assert.Equal(10000, stored.RefundedCentavos);
            Assert.Equal(PaymentStatus.PartiallyRefunded, stored.Status);
        }
    }

    [Fact]
    public async Task DeadLetter_IsParkedAndCanBeReplayedByStaff()
    {
        var payment = await CreatePendingPaymentAsync();
        var refund = RefundPayload("evt_refund_dl", "ref_dl_1", "pay_test_deadletter", 10000, "succeeded");

        var earlyRefund = await PostWebhookAsync(_factory.CreateClient(), refund);
        Assert.Equal(HttpStatusCode.OK, earlyRefund.StatusCode);

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var clinicTime = scope.ServiceProvider.GetRequiredService<ClinicTime>();
            var record = await db.PaymentWebhookEvents.SingleAsync(candidate => candidate.EventId == "evt_refund_dl");
            record.NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();

            var processor = new PaymentWebhookProcessor(
                db,
                new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Payments:Webhook:MaxAttempts"] = "1",
                        ["Payments:Webhook:BackoffSeconds"] = "1",
                    })
                    .Build(),
                clinicTime);
            await processor.ProcessPendingOnceAsync(CancellationToken.None);
        }

        Guid deadLetterId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var dead = await db.PaymentWebhookEvents.AsNoTracking()
                .SingleAsync(candidate => candidate.EventId == "evt_refund_dl");
            Assert.NotNull(dead.DeadLetteredAtUtc);
            Assert.Null(dead.ProcessedAtUtc);
            Assert.Equal("payment_not_found", dead.LastError);
            deadLetterId = dead.Id;
        }

        var paid = PaidPayload("evt_paid_after_dl", payment.SessionId, "pay_test_deadletter", 50000);
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(_factory.CreateClient(), paid)).StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var stored = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId);
            Assert.Equal(PaymentStatus.Paid, stored.Status);
            Assert.Equal(0, stored.RefundedCentavos);
        }

        var patient = _factory.CreatePatientClient(payment.PatientId);
        var forbidden = await patient.PostAsync(
            $"/v1/payments/webhooks/dead-letters/{deadLetterId}/replay", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var staff = _factory.CreateStaffClient();
        var replay = await staff.PostAsync(
            $"/v1/payments/webhooks/dead-letters/{deadLetterId}/replay", null);

        Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var stored = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId);
            Assert.Equal(PaymentStatus.PartiallyRefunded, stored.Status);
            Assert.Equal(10000, stored.RefundedCentavos);
            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == payment.PaymentId)
                .ToListAsync();
            Assert.Equal(2, ledger.Count);
            Assert.Equal(40000, ledger.Sum(entry => entry.AmountCentavos));
            var replayed = await db.PaymentWebhookEvents.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == deadLetterId);
            Assert.NotNull(replayed.ProcessedAtUtc);
            Assert.Null(replayed.DeadLetteredAtUtc);
        }
    }

    [Fact]
    public async Task Reconciliation_AppliesMissedProviderPaid()
    {
        var payment = await CreatePendingPaymentAsync();
        GetFake().MarkPaid(payment.SessionId, "pay_reconciled_1");

        using var scope = _factory.CreateScope();
        var reconciliation = scope.ServiceProvider.GetRequiredService<PaymentReconciliation>();
        await reconciliation.ReconcileOnceAsync(CancellationToken.None);

        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var stored = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId);
        Assert.Equal(PaymentStatus.Paid, stored.Status);
        Assert.Equal("pay_reconciled_1", stored.ProviderPaymentId);
        Assert.Single(await db.PaymentLedgerEntries.AsNoTracking()
            .Where(entry => entry.PaymentId == payment.PaymentId)
            .ToListAsync());
        var audit = await db.AuditLogs.AsNoTracking()
            .SingleAsync(entry => entry.ResourceId == payment.PaymentId && entry.Action == "payment.paid");
        Assert.Equal("reconciliation", audit.ActorRole);
    }

    [Fact]
    public async Task Reconciliation_DriftIncrementsMetricAndAudits()
    {
        var payment = await CreatePendingPaymentAsync();
        var patient = _factory.CreatePatientClient(payment.PatientId);
        GetFake().MarkPaid(payment.SessionId, "pay_reconciled_drift");
        var confirmed = await patient.PostAsync($"/v1/payments/{payment.PaymentId}/confirm", null);
        confirmed.EnsureSuccessStatusCode();
        GetFake().MarkExpired(payment.SessionId);

        long measurements = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ClinicMetrics.MeterName && instrument.Name == "clinic.payments.drift")
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, _, _) =>
            Interlocked.Add(ref measurements, measurement));
        listener.Start();

        using var scope = _factory.CreateScope();
        var reconciliation = scope.ServiceProvider.GetRequiredService<PaymentReconciliation>();
        var drifts = await reconciliation.ReconcileOnceAsync(CancellationToken.None);

        Assert.True(drifts >= 1);
        Assert.True(Interlocked.Read(ref measurements) >= 1);
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var stored = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == payment.PaymentId);
        Assert.Equal(PaymentStatus.Paid, stored.Status);
        var driftAudit = await db.AuditLogs.AsNoTracking()
            .SingleAsync(entry => entry.ResourceId == payment.PaymentId && entry.Action == "payment.drift");
        Assert.Equal("reconciliation", driftAudit.ActorRole);
        Assert.Contains("state_conflict", driftAudit.Details);
    }

    private FakePaymentProvider GetFake()
    {
        using var scope = _factory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FakePaymentProvider>();
    }

    private async Task<HttpResponseMessage> PostWebhookAsync(
        HttpClient client,
        byte[] body,
        string provider = "fake",
        DateTimeOffset? timestamp = null,
        byte[]? signatureBody = null,
        string? secret = null)
    {
        string webhookSecret;
        using (var scope = _factory.CreateScope())
            webhookSecret = scope.ServiceProvider.GetRequiredService<IOptions<PaymentsOptions>>().Value.WebhookSecret;

        var ts = timestamp ?? DateTimeOffset.UtcNow;
        var header = PaymentWebhookSignature.Header(
            secret ?? webhookSecret,
            ts.ToUnixTimeSeconds(),
            signatureBody ?? body);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/payments/webhooks/{provider}")
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("Paymongo-Signature", header);
        return await client.SendAsync(request);
    }

    private async Task<SeededPayment> CreatePendingPaymentAsync()
    {
        Guid patientId;
        Guid bookingId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var doctorId = ClinicId.New();
            patientId = ClinicId.New();
            var slotId = ClinicId.New();
            bookingId = ClinicId.New();
            var now = DateTime.UtcNow;
            var startsAt = now.AddDays(30);
            db.Doctors.Add(new Doctor(doctorId, "Dr Webhook"));
            db.Patients.Add(new Patient(patientId, "Webhook Patient", $"{patientId:N}@example.test"));
            db.Slots.Add(new Slot(slotId, doctorId, startsAt, true));
            db.Bookings.Add(new Booking(bookingId, slotId, patientId, now, startsAt));
            await db.SaveChangesAsync();
        }

        var patient = _factory.CreatePatientClient(patientId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/payments/checkout")
        {
            Content = JsonContent.Create(new { bookingId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await patient.SendAsync(request);
        created.EnsureSuccessStatusCode();
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        return new SeededPayment(
            patientId,
            createdBody.GetProperty("id").GetGuid(),
            createdBody.GetProperty("providerSessionId").GetString()!);
    }

    private static byte[] PaidPayload(
        string eventId,
        string sessionId,
        string paymentId,
        long amount,
        bool livemode = false,
        string currency = "PHP") =>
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
        string eventId,
        string refundId,
        string paymentId,
        long amount,
        string status,
        bool livemode = false) =>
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

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record SeededPayment(Guid PatientId, Guid PaymentId, string SessionId);
}
