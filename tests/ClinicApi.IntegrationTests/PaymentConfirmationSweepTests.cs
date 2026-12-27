using System.Diagnostics.Metrics;
using System.Net;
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

public class PaymentConfirmationSweepTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public PaymentConfirmationSweepTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Sweep_MarksPaidAndExpiresStaleOrProviderExpiredSessions_WithoutClientConfirm()
    {
        var paid = await CreatePendingPaymentAsync();
        var providerExpired = await CreatePendingPaymentAsync();
        var stale = await CreatePendingPaymentAsync();
        var fake = GetFake();
        fake.MarkPaid(paid.SessionId, "pay_auto_1");
        fake.MarkExpired(providerExpired.SessionId);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var old = DateTime.UtcNow.AddHours(-2);
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Payments" SET "CreatedAtUtc" = {1} WHERE "Id" = {0}""",
                stale.PaymentId,
                old);
        }

        using (var scope = _factory.CreateScope())
        {
            var sweep = scope.ServiceProvider.GetRequiredService<PaymentConfirmationSweep>();
            var transitioned = await sweep.SweepOnceAsync(CancellationToken.None);
            Assert.Equal(3, transitioned);
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var storedPaid = await db.Payments.AsNoTracking()
                .SingleAsync(payment => payment.Id == paid.PaymentId);
            Assert.Equal(PaymentStatus.Paid, storedPaid.Status);
            Assert.Equal("pay_auto_1", storedPaid.ProviderPaymentId);
            Assert.Null(storedPaid.ConfirmationLeaseToken);
            var storedProviderExpired = await db.Payments.AsNoTracking()
                .SingleAsync(payment => payment.Id == providerExpired.PaymentId);
            Assert.Equal(PaymentStatus.Expired, storedProviderExpired.Status);
            var storedStale = await db.Payments.AsNoTracking()
                .SingleAsync(payment => payment.Id == stale.PaymentId);
            Assert.Equal(PaymentStatus.Expired, storedStale.Status);

            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == paid.PaymentId)
                .ToListAsync();
            Assert.Single(ledger);
            Assert.Equal(PaymentLedgerEntry.DepositPaidKind, ledger[0].Kind);
            Assert.Equal(50000, ledger[0].AmountCentavos);
            Assert.False(await db.PaymentLedgerEntries.AnyAsync(entry =>
                entry.PaymentId == providerExpired.PaymentId || entry.PaymentId == stale.PaymentId));
        }
    }

    [Fact]
    public async Task Sweep_BacksOffFailureAndRespectsBatchSize()
    {
        var first = await CreatePendingPaymentAsync();
        var second = await CreatePendingPaymentAsync();
        var fake = GetFake();
        fake.MarkPaid(first.SessionId, "pay_backoff_1");
        fake.MarkPaid(second.SessionId, "pay_backoff_2");
        var settings = new Dictionary<string, string?>
        {
            ["Payments:Confirmation:BatchSize"] = "1",
            ["Payments:Confirmation:BaseBackoffSeconds"] = "60",
            ["Payments:Confirmation:MaxBackoffSeconds"] = "300",
        };
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Payments" SET "CreatedAtUtc" = {1} WHERE "Id" = {0}""",
                first.PaymentId,
                DateTime.UtcNow.AddMinutes(-10));
        }

        fake.FailNext(new HttpRequestException("provider down"));
        using (var scope = _factory.CreateScope())
        {
            var sweep = CreateSweep(scope, settings);
            Assert.Equal(0, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var pending = await db.Payments.AsNoTracking()
                .SingleAsync(payment => payment.Id == first.PaymentId);
            Assert.Equal(PaymentStatus.Pending, pending.Status);
            Assert.Equal(1, pending.ConfirmationAttempts);
            Assert.NotNull(pending.ConfirmationNextAttemptAtUtc);
            Assert.True(pending.ConfirmationNextAttemptAtUtc > DateTime.UtcNow);
            Assert.Null(pending.ConfirmationLeaseToken);

            var confirmCalls = fake.Requests.Count(request => request.Operation == "confirm");
            var sweep = CreateSweep(scope, settings);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
            Assert.Equal(confirmCalls + 1, fake.Requests.Count(request => request.Operation == "confirm"));
            var stillPending = await db.Payments.AsNoTracking()
                .SingleAsync(payment => payment.Id == first.PaymentId);
            Assert.Equal(PaymentStatus.Pending, stillPending.Status);
            Assert.Equal(1, stillPending.ConfirmationAttempts);
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Payments" SET "ConfirmationNextAttemptAtUtc" = {1} WHERE "Id" = {0}""",
                first.PaymentId,
                DateTime.UtcNow.AddMinutes(-1));
            var sweep = CreateSweep(scope, settings);
            Assert.Equal(1, await sweep.SweepOnceAsync(CancellationToken.None));
            Assert.Equal(0, await sweep.SweepOnceAsync(CancellationToken.None));
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(
                PaymentStatus.Paid,
                (await db.Payments.AsNoTracking().SingleAsync(payment => payment.Id == first.PaymentId)).Status);
            Assert.Equal(
                PaymentStatus.Paid,
                (await db.Payments.AsNoTracking().SingleAsync(payment => payment.Id == second.PaymentId)).Status);
            Assert.Equal(2, await db.PaymentLedgerEntries.AsNoTracking().CountAsync(entry =>
                entry.PaymentId == first.PaymentId || entry.PaymentId == second.PaymentId));
        }
    }

    [Fact]
    public async Task SweepAndConfirmRace_WritesOneLedgerRow()
    {
        var payment = await CreatePendingPaymentAsync();
        var fake = GetFake();
        fake.MarkPaid(payment.SessionId, "pay_race_1");
        fake.HoldNextGetSession(2);
        var patient = _factory.CreatePatientClient(payment.PatientId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var scope = _factory.CreateScope();
        var sweep = scope.ServiceProvider.GetRequiredService<PaymentConfirmationSweep>();

        var confirmTask = patient.PostAsync(
            $"/v1/payments/{payment.PaymentId}/confirm", null, timeout.Token);
        var sweepTask = sweep.SweepOnceAsync(timeout.Token);
        await Task.WhenAll(confirmTask, sweepTask);

        var confirmResponse = await confirmTask;
        Assert.Equal(HttpStatusCode.OK, confirmResponse.StatusCode);
        using (var check = _factory.CreateScope())
        {
            var db = check.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var stored = await db.Payments.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == payment.PaymentId);
            Assert.Equal(PaymentStatus.Paid, stored.Status);
            Assert.Equal(1, await db.PaymentLedgerEntries.CountAsync(
                entry => entry.PaymentId == payment.PaymentId));
            Assert.Equal(1, await db.AuditLogs.CountAsync(entry =>
                entry.ResourceId == payment.PaymentId && entry.Action == "payment.paid"));
        }
    }

    [Fact]
    public async Task Sweep_ReportsOverduePendingLag()
    {
        var first = await CreatePendingPaymentAsync();
        var second = await CreatePendingPaymentAsync();
        var fake = GetFake();
        fake.MarkPaid(first.SessionId, "pay_lag_1");
        fake.MarkPaid(second.SessionId, "pay_lag_2");
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var overdue = DateTime.UtcNow.AddMinutes(-5);
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Payments" SET "CreatedAtUtc" = {1}, "ConfirmationNextAttemptAtUtc" = {1} WHERE "Id" = {0}""",
                first.PaymentId,
                overdue);
            await db.Database.ExecuteSqlRawAsync(
                """UPDATE "Payments" SET "CreatedAtUtc" = {1}, "ConfirmationNextAttemptAtUtc" = {1} WHERE "Id" = {0}""",
                second.PaymentId,
                overdue);
        }

        double measured = -1;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == ClinicMetrics.MeterName &&
                instrument.Name == "clinic.payments.confirmation_lag")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, measurement, _, _) => measured = measurement);
        listener.Start();
        var settings = new Dictionary<string, string?>
        {
            ["Payments:Confirmation:BatchSize"] = "1",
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

    private PaymentConfirmationSweep CreateSweep(
        IServiceScope scope,
        Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        return new PaymentConfirmationSweep(
            scope.ServiceProvider.GetRequiredService<ClinicDbContext>(),
            GetFake(),
            configuration,
            scope.ServiceProvider.GetRequiredService<ClinicTime>());
    }

    private FakePaymentProvider GetFake()
    {
        using var scope = _factory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FakePaymentProvider>();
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
            db.Doctors.Add(new Doctor(doctorId, "Dr Confirmation"));
            db.Patients.Add(new Patient(patientId, "Confirmation Patient", $"{patientId:N}@example.test"));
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

    private sealed record SeededPayment(Guid PatientId, Guid PaymentId, string SessionId);
}
