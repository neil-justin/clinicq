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

namespace ClinicApi.IntegrationTests;

public class PaymentCancellationRefundTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public PaymentCancellationRefundTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Cancellation_WithProviderDown_SucceedsAndWorkerLaterRefundsOnce()
    {
        var seeded = await SeedBookingAsync();
        var paid = await CreatePaidPaymentAsync(seeded);
        var fake = GetFake();
        var requestsBeforeCancel = fake.Requests.Count;
        fake.FailNext(new HttpRequestException("provider down"));

        var cancelled = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");

        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(requestsBeforeCancel, fake.Requests.Count);
        Guid intentId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.Bookings.AnyAsync(booking => booking.Id == seeded.BookingId));
            var intent = await db.PaymentCancellationIntents.AsNoTracking()
                .SingleAsync(candidate => candidate.PaymentId == paid.PaymentId);
            Assert.Null(intent.CompletedAtUtc);
            Assert.Null(intent.DeadLetteredAtUtc);
            intentId = intent.Id;
            Assert.Contains(
                await db.AuditLogs.AsNoTracking()
                    .Where(entry => entry.ResourceId == seeded.BookingId)
                    .Select(entry => entry.Action)
                    .ToListAsync(),
                action => action == "booking.cancelled");
            Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(entry =>
                entry.ResourceId == intentId && entry.Action == "payment.refund_queued"));
        }

        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope);
            Assert.Equal(0, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var failed = await db.PaymentCancellationIntents.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == intentId);
            Assert.Equal(1, failed.Attempts);
            Assert.Equal("provider_unavailable", failed.LastError);
            Assert.Null(failed.DeadLetteredAtUtc);
            Assert.NotNull(failed.NextAttemptAtUtc);
            Assert.Equal(
                PaymentStatus.Paid,
                (await db.Payments.AsNoTracking().SingleAsync(payment => payment.Id == paid.PaymentId)).Status);
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "PaymentCancellationIntents" SET "NextAttemptAtUtc" = {1} WHERE "Id" = {0}""",
                intentId,
                DateTime.UtcNow.AddMinutes(-1));
        }

        var refundsBefore = fake.Requests.Count(request => request.Operation == "refund");
        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var payment = await db.Payments.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == paid.PaymentId);
            Assert.Equal(PaymentStatus.Refunded, payment.Status);
            Assert.Equal(50000, payment.RefundedCentavos);
            var intent = await db.PaymentCancellationIntents.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == intentId);
            Assert.NotNull(intent.CompletedAtUtc);
            Assert.Null(intent.DeadLetteredAtUtc);
            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == paid.PaymentId)
                .OrderBy(entry => entry.OccurredAtUtc)
                .ToListAsync();
            Assert.Equal(2, ledger.Count);
            Assert.Equal(
                [PaymentLedgerEntry.DepositPaidKind, PaymentLedgerEntry.RefundKind],
                ledger.Select(entry => entry.Kind).ToArray());
            Assert.Equal(
                [50000L, -50000L],
                ledger.Select(entry => entry.AmountCentavos).ToArray());
        }

        Assert.Equal(refundsBefore + 1, fake.Requests.Count(request => request.Operation == "refund"));
    }

    [Fact]
    public async Task Cancellation_ExpiresPendingCheckoutWithoutRefund()
    {
        var seeded = await SeedBookingAsync();
        var pending = await CreatePendingPaymentAsync(seeded);
        var refundsBefore = GetFake().Requests.Count(request => request.Operation == "refund");

        var cancelled = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);

        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var payment = await db.Payments.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == pending.PaymentId);
            Assert.Equal(PaymentStatus.Expired, payment.Status);
            Assert.Equal(0, payment.RefundedCentavos);
            Assert.False(await db.PaymentLedgerEntries.AnyAsync(entry => entry.PaymentId == pending.PaymentId));
            Assert.True(await db.PaymentCancellationIntents.AsNoTracking().AnyAsync(intent =>
                intent.PaymentId == pending.PaymentId && intent.CompletedAtUtc != null));
        }

        Assert.Equal(refundsBefore, GetFake().Requests.Count(request => request.Operation == "refund"));
    }

    [Fact]
    public async Task Cancellation_RacePaidBooking_RefundsRemainingDepositOnce()
    {
        var seeded = await SeedBookingAsync();
        var pending = await CreatePendingPaymentAsync(seeded);
        var cancelled = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        GetFake().MarkPaid(pending.SessionId, "pay_cancel_race");

        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var payment = await db.Payments.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == pending.PaymentId);
            Assert.Equal(PaymentStatus.Refunded, payment.Status);
            Assert.Equal("pay_cancel_race", payment.ProviderPaymentId);
            Assert.Equal(50000, payment.RefundedCentavos);
            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == pending.PaymentId)
                .OrderBy(entry => entry.OccurredAtUtc)
                .ToListAsync();
            Assert.Equal(
                [PaymentLedgerEntry.DepositPaidKind, PaymentLedgerEntry.RefundKind],
                ledger.Select(entry => entry.Kind).ToArray());
            Assert.Equal(0, ledger.Sum(entry => entry.AmountCentavos));
            var audits = await db.AuditLogs.AsNoTracking()
                .Where(entry => entry.ResourceId == pending.PaymentId)
                .ToListAsync();
            Assert.Contains(audits, entry =>
                entry.Action == "payment.paid" && entry.ActorRole == "cancellation");
            Assert.Contains(audits, entry =>
                entry.Action == "payment.refunded" && entry.ActorRole == "cancellation");
        }
    }

    [Fact]
    public async Task Cancellation_PartialPriorRefund_ReachesRefunded()
    {
        var seeded = await SeedBookingAsync();
        var paid = await CreatePaidPaymentAsync(seeded);
        var staff = _factory.CreateStaffClient();
        var partial = await PostRefundAsync(staff, paid.PaymentId, 10000, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);

        var cancelled = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var payment = await db.Payments.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == paid.PaymentId);
            Assert.Equal(PaymentStatus.Refunded, payment.Status);
            Assert.Equal(50000, payment.RefundedCentavos);
            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == paid.PaymentId)
                .OrderBy(entry => entry.OccurredAtUtc)
                .ToListAsync();
            Assert.Equal(
                [50000L, -10000L, -40000L],
                ledger.Select(entry => entry.AmountCentavos).ToArray());
        }
    }

    [Fact]
    public async Task Cancellation_DuplicateClaims_WriteOneLedgerRow()
    {
        var seeded = await SeedBookingAsync();
        var paid = await CreatePaidPaymentAsync(seeded);
        var cancelled = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);

        using (var first = _factory.CreateScope())
        using (var second = _factory.CreateScope())
        {
            var firstSweep = CreateSweep(first);
            var secondSweep = CreateSweep(second);
            var results = await Task.WhenAll(
                firstSweep.SweepOnceAsync(CancellationToken.None),
                secondSweep.SweepOnceAsync(CancellationToken.None));
            Assert.Equal(1, results.Sum());
        }

        Guid intentId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var refunds = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == paid.PaymentId &&
                    entry.Kind == PaymentLedgerEntry.RefundKind)
                .ToListAsync();
            Assert.Single(refunds);
            Assert.Equal(-50000, refunds[0].AmountCentavos);
            intentId = await db.PaymentCancellationIntents.AsNoTracking()
                .Where(intent => intent.PaymentId == paid.PaymentId)
                .Select(intent => intent.Id)
                .SingleAsync();
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE "PaymentCancellationIntents"
                SET "CompletedAtUtc" = NULL, "LeaseToken" = NULL, "LeaseOwner" = NULL,
                    "LeaseUntilUtc" = NULL, "NextAttemptAtUtc" = NULL
                WHERE "Id" = {0}
                """,
                intentId);
        }

        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(1, await db.PaymentLedgerEntries.CountAsync(entry =>
                entry.PaymentId == paid.PaymentId && entry.Kind == PaymentLedgerEntry.RefundKind));
            Assert.Equal(
                PaymentStatus.Refunded,
                (await db.Payments.AsNoTracking().SingleAsync(payment => payment.Id == paid.PaymentId)).Status);
        }
    }

    [Fact]
    public async Task Cancellation_SweepReportsOverdueLagMetric()
    {
        var first = await SeedBookingAsync();
        var second = await SeedBookingAsync();
        var firstPayment = await CreatePaidPaymentAsync(first);
        var secondPayment = await CreatePaidPaymentAsync(second);
        await _factory.CreatePatientClient(first.PatientId)
            .DeleteAsync($"/v1/bookings/{first.BookingId}");
        await _factory.CreatePatientClient(second.PatientId)
            .DeleteAsync($"/v1/bookings/{second.BookingId}");
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var overdue = DateTime.UtcNow.AddMinutes(-5);
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE "PaymentCancellationIntents"
                SET "CreatedAtUtc" = {1}, "NextAttemptAtUtc" = {1}
                WHERE "PaymentId" = {0}
                """,
                firstPayment.PaymentId,
                overdue);
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE "PaymentCancellationIntents"
                SET "CreatedAtUtc" = {1}, "NextAttemptAtUtc" = {1}
                WHERE "PaymentId" = {0}
                """,
                secondPayment.PaymentId,
                overdue);
        }

        double measured = -1;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ClinicMetrics.MeterName &&
                instrument.Name == "clinic.payments.cancellation_refund_lag")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, measurement, _, _) => measured = measurement);
        listener.Start();
        var settings = new Dictionary<string, string?>
        {
            ["Payments:Cancellation:BatchSize"] = "1",
        };

        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope, settings);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
            Assert.True(await sweep.GetLagSecondsAsync(CancellationToken.None) > 200);
        }
        listener.RecordObservableInstruments();
        Assert.True(measured > 200);

        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope, settings);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
            Assert.True(await sweep.GetLagSecondsAsync(CancellationToken.None) < 5);
        }
    }

    [Fact]
    public async Task Cancellation_AfterStartTime_DoesNotQueueRefund_StaffCanRefundManually()
    {
        var seeded = await SeedBookingAsync();
        var paid = await CreatePaidPaymentAsync(seeded);
        var past = DateTime.UtcNow.AddHours(-1);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Bookings" SET "SlotStartsAtUtc" = {1} WHERE "Id" = {0}""",
                seeded.BookingId,
                past);
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Slots" SET "StartsAtUtc" = {1} WHERE "Id" = {0}""",
                seeded.SlotId,
                past);
        }

        var cancelled = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.PaymentCancellationIntents.AnyAsync(intent =>
                intent.PaymentId == paid.PaymentId));
            Assert.Equal(
                PaymentStatus.Paid,
                (await db.Payments.AsNoTracking().SingleAsync(payment => payment.Id == paid.PaymentId)).Status);
            var sweep = CreateSweep(scope);
            Assert.Equal(0, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        var manual = await PostRefundAsync(
            _factory.CreateStaffClient(), paid.PaymentId, 50000, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(
                PaymentStatus.Refunded,
                (await db.Payments.AsNoTracking().SingleAsync(payment => payment.Id == paid.PaymentId)).Status);
        }
    }

    [Fact]
    public async Task Cancellation_DeadLetter_IsReplayedByStaffAndRefundsOnce()
    {
        var seeded = await SeedBookingAsync();
        var paid = await CreatePaidPaymentAsync(seeded);
        await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");
        GetFake().FailNext(new HttpRequestException("provider down"));
        var settings = new Dictionary<string, string?>
        {
            ["Payments:Cancellation:MaxAttempts"] = "1",
        };
        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope, settings);
            Assert.Equal(0, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        Guid intentId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var intent = await db.PaymentCancellationIntents.AsNoTracking()
                .SingleAsync(candidate => candidate.PaymentId == paid.PaymentId);
            Assert.NotNull(intent.DeadLetteredAtUtc);
            Assert.Null(intent.CompletedAtUtc);
            Assert.Equal("provider_unavailable", intent.LastError);
            intentId = intent.Id;
        }

        var forbidden = await _factory.CreatePatientClient(seeded.PatientId)
            .PostAsync($"/v1/payments/cancellation-intents/{intentId}/replay", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var staff = _factory.CreateStaffClient();
        var replay = await staff.PostAsync($"/v1/payments/cancellation-intents/{intentId}/replay", null);
        Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        var missing = await staff.PostAsync(
            $"/v1/payments/cancellation-intents/{Guid.NewGuid()}/replay", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope, settings);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var payment = await db.Payments.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == paid.PaymentId);
            Assert.Equal(PaymentStatus.Refunded, payment.Status);
            var intent = await db.PaymentCancellationIntents.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == intentId);
            Assert.NotNull(intent.CompletedAtUtc);
            Assert.Null(intent.DeadLetteredAtUtc);
            Assert.Equal(1, await db.PaymentLedgerEntries.CountAsync(entry =>
                entry.PaymentId == paid.PaymentId && entry.Kind == PaymentLedgerEntry.RefundKind));
        }
    }

    [Fact]
    public async Task Cancellation_WebhookAndReconciliationConfirmRefundWithoutDuplicateLedger()
    {
        var seeded = await SeedBookingAsync();
        var paid = await CreatePaidPaymentAsync(seeded);
        await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync($"/v1/bookings/{seeded.BookingId}");
        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        string refundId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            refundId = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == paid.PaymentId &&
                    entry.Kind == PaymentLedgerEntry.RefundKind)
                .Select(entry => entry.ProviderReference)
                .SingleAsync() ?? "";
        }
        Assert.NotEmpty(refundId);

        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = new
            {
                id = "evt_cancel_refund_settled",
                type = "event",
                attributes = new
                {
                    type = "payment.refund.updated",
                    livemode = false,
                    created_at = 1700000000,
                    data = new
                    {
                        id = refundId,
                        type = "refund",
                        attributes = new
                        {
                            payment_id = paid.ProviderPaymentId,
                            amount = 50000,
                            currency = "PHP",
                            status = "succeeded",
                        },
                    },
                },
            },
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/payments/webhooks/fake")
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(
            "Paymongo-Signature",
            GetFake().CreateWebhookSignatureHeader(body, DateTimeOffset.UtcNow));
        var webhook = await _factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(1, await db.PaymentLedgerEntries.CountAsync(entry =>
                entry.PaymentId == paid.PaymentId && entry.Kind == PaymentLedgerEntry.RefundKind));
            var payment = await db.Payments.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == paid.PaymentId);
            Assert.Equal(PaymentStatus.Refunded, payment.Status);
            Assert.Equal(50000, payment.RefundedCentavos);

            var reconciliation = scope.ServiceProvider.GetRequiredService<PaymentReconciliation>();
            Assert.Equal(0, await reconciliation.ReconcileOnceAsync(CancellationToken.None));
            Assert.Equal(1, await db.PaymentLedgerEntries.CountAsync(entry =>
                entry.PaymentId == paid.PaymentId && entry.Kind == PaymentLedgerEntry.RefundKind));
        }
    }

    private PaymentCancellationSweep CreateSweep(
        IServiceScope scope,
        Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>())
            .Build();
        return new PaymentCancellationSweep(
            scope.ServiceProvider.GetRequiredService<ClinicDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPaymentProvider>(),
            configuration,
            scope.ServiceProvider.GetRequiredService<ClinicTime>());
    }

    private FakePaymentProvider GetFake()
    {
        using var scope = _factory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FakePaymentProvider>();
    }

    private async Task<SeededBooking> SeedBookingAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        var bookingId = ClinicId.New();
        var now = DateTime.UtcNow;
        var startsAt = now.AddDays(30);
        db.Doctors.Add(new Doctor(doctorId, "Dr Cancellation"));
        db.Patients.Add(new Patient(patientId, "Cancellation Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(slotId, doctorId, startsAt, true));
        db.Bookings.Add(new Booking(bookingId, slotId, patientId, now, startsAt));
        await db.SaveChangesAsync();
        return new SeededBooking(patientId, bookingId, slotId);
    }

    private async Task<SeededPayment> CreatePendingPaymentAsync(SeededBooking booking)
    {
        var patient = _factory.CreatePatientClient(booking.PatientId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/payments/checkout")
        {
            Content = JsonContent.Create(new { bookingId = booking.BookingId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await patient.SendAsync(request);
        created.EnsureSuccessStatusCode();
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        return new SeededPayment(
            createdBody.GetProperty("id").GetGuid(),
            createdBody.GetProperty("providerSessionId").GetString()!,
            "");
    }

    private async Task<SeededPayment> CreatePaidPaymentAsync(SeededBooking booking)
    {
        var pending = await CreatePendingPaymentAsync(booking);
        var providerPaymentId = $"pay_{ClinicId.New():N}";
        GetFake().MarkPaid(pending.SessionId, providerPaymentId);
        var confirmed = await _factory.CreatePatientClient(booking.PatientId)
            .PostAsync($"/v1/payments/{pending.PaymentId}/confirm", null);
        confirmed.EnsureSuccessStatusCode();
        return pending with { ProviderPaymentId = providerPaymentId };
    }

    private static Task<HttpResponseMessage> PostRefundAsync(
        HttpClient client,
        Guid paymentId,
        long amountCentavos,
        string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/payments/{paymentId}/refunds")
        {
            Content = JsonContent.Create(new { amountCentavos }),
        };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private sealed record SeededBooking(Guid PatientId, Guid BookingId, Guid SlotId);

    private sealed record SeededPayment(Guid PaymentId, string SessionId, string ProviderPaymentId);
}
