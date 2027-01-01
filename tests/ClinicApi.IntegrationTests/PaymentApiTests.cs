using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ClinicApi.IntegrationTests;

public class PaymentApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public PaymentApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Deposit_IsChargedOnlyAfterServerConfirmation_AndAudited()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var key = Guid.NewGuid().ToString();

        var created = await PostCheckoutAsync(patient, seeded.BookingId, key);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();
        var sessionId = createdBody.GetProperty("providerSessionId").GetString();
        Assert.NotNull(sessionId);
        Assert.Equal("pending", createdBody.GetProperty("status").GetString());
        Assert.Equal(50000, createdBody.GetProperty("amountCentavos").GetInt64());
        Assert.Equal("PHP", createdBody.GetProperty("currency").GetString());
        Assert.Equal(0, createdBody.GetProperty("refundedCentavos").GetInt64());
        Assert.Contains("checkout.fake.test", createdBody.GetProperty("checkoutUrl").GetString());
        Assert.Contains(
            GetFake().Requests,
            request => request.Operation == "create" && request.IdempotencyKey == key);

        var fake = GetFake();
        fake.MarkPaid(sessionId!, "pay_fake_123");

        var beforeConfirm = await patient.GetAsync($"/v1/payments/{paymentId}");
        var beforeConfirmBody = await beforeConfirm.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", beforeConfirmBody.GetProperty("status").GetString());

        var confirmed = await PostConfirmAsync(patient, paymentId);

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var confirmedBody = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("paid", confirmedBody.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, confirmedBody.GetProperty("paidAtUtc").ValueKind);

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var ledger = await db.PaymentLedgerEntries.AsNoTracking()
            .SingleAsync(entry => entry.PaymentId == paymentId);
        Assert.Equal(PaymentLedgerEntry.DepositPaidKind, ledger.Kind);
        Assert.Equal(50000, ledger.AmountCentavos);
        Assert.Equal("pay_fake_123", ledger.ProviderReference);
        Assert.Equal(seeded.BookingId, ledger.BookingId);
        Assert.Equal(seeded.PatientId, ledger.PatientId);

        var audit = await db.AuditLogs.AsNoTracking()
            .Where(entry => entry.PatientId == seeded.PatientId && entry.ResourceId == paymentId)
            .ToListAsync();
        Assert.Contains(audit, entry => entry.Action == "payment.checkout_created");
        Assert.Contains(audit, entry => entry.Action == "payment.viewed");
        Assert.Contains(audit, entry => entry.Action == "payment.paid");
        Assert.All(audit, entry =>
        {
            Assert.Equal("Payment", entry.ResourceType);
            Assert.DoesNotContain("@example.test", entry.Details);
            Assert.DoesNotContain("Payment Patient", entry.Details);
        });
    }

    [Fact]
    public async Task Checkout_IgnoresOrphanPendingPaymentWithoutProviderSession()
    {
        var seeded = await SeedBookingAsync();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var now = DateTime.UtcNow;
            db.Payments.Add(new Payment
            {
                Id = ClinicId.New(),
                BookingId = seeded.BookingId,
                PatientId = seeded.PatientId,
                Provider = "fake",
                Status = PaymentStatus.Pending,
                AmountCentavos = 50000,
                Currency = "PHP",
                IdempotencyKey = $"seed-orphan-{Guid.NewGuid():N}",
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
            await db.SaveChangesAsync();
        }

        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var verify = _factory.CreateScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var payments = await verifyDb.Payments.AsNoTracking()
            .Where(payment => payment.BookingId == seeded.BookingId)
            .ToListAsync();
        Assert.Equal(2, payments.Count);
        Assert.Contains(payments, payment => payment.Status == PaymentStatus.Expired && payment.ProviderSessionId == null);
        Assert.Contains(payments, payment => payment.Status == PaymentStatus.Pending && payment.ProviderSessionId != null);
    }

    [Fact]
    public async Task Checkout_ReplaysSamePaymentForSameKey()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var key = Guid.NewGuid().ToString();

        var first = await PostCheckoutAsync(patient, seeded.BookingId, key);
        var second = await PostCheckoutAsync(patient, seeded.BookingId, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(firstBody.GetProperty("id").GetGuid(), secondBody.GetProperty("id").GetGuid());
        Assert.Equal(1, GetFake().Requests.Count(request =>
            request.Operation == "create" && request.IdempotencyKey == key));

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(1, await db.Payments.CountAsync(payment => payment.BookingId == seeded.BookingId));
    }

    [Fact]
    public async Task Checkout_WithoutIdempotencyKeyReturnsProblem()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);

        var response = await PostCheckoutAsync(patient, seeded.BookingId, key: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("missing_idempotency_key", await ProblemCode(response));
    }

    [Fact]
    public async Task Checkout_AnotherPatientsBookingReturns404()
    {
        var seeded = await SeedBookingAsync();
        var otherPatient = _factory.CreatePatientClient(Guid.NewGuid());

        var response = await PostCheckoutAsync(otherPatient, seeded.BookingId, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("booking_not_found", await ProblemCode(response));
    }

    [Fact]
    public async Task Checkout_ProviderFailureReturns503AndSameKeyCanRetry()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var key = Guid.NewGuid().ToString();
        GetFake().FailNext(new HttpRequestException("provider down"));

        var failed = await PostCheckoutAsync(patient, seeded.BookingId, key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal("payment_provider_unavailable", await ProblemCode(failed));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.Payments.AnyAsync(payment => payment.IdempotencyKey == key));
        }

        var retried = await PostCheckoutAsync(patient, seeded.BookingId, key);

        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.True(await db.Payments.AnyAsync(payment => payment.IdempotencyKey == key));
        }
    }

    [Fact]
    public async Task Confirm_ProviderTimeoutReturns503AndLeavesPaymentPending()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();
        var sessionId = createdBody.GetProperty("providerSessionId").GetString()!;
        var fake = GetFake();
        fake.MarkPaid(sessionId, "pay_fake_timeout");
        fake.FailNext(new TimeoutException("provider timeout"));

        var timedOut = await PostConfirmAsync(patient, paymentId);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        Assert.Equal("payment_provider_unavailable", await ProblemCode(timedOut));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var payment = await db.Payments.AsNoTracking().SingleAsync(candidate => candidate.Id == paymentId);
            Assert.Equal(PaymentStatus.Pending, payment.Status);
            Assert.False(await db.PaymentLedgerEntries.AnyAsync(entry => entry.PaymentId == paymentId));
        }

        var confirmed = await PostConfirmAsync(patient, paymentId);

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal("paid", (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Confirm_AmountMismatchLeavesPaymentPending()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();
        var sessionId = createdBody.GetProperty("providerSessionId").GetString()!;
        GetFake().MarkPaid(sessionId, "pay_fake_short", amountCentavos: 123);

        var response = await PostConfirmAsync(patient, paymentId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("payment_amount_mismatch", await ProblemCode(response));
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(
            PaymentStatus.Pending,
            (await db.Payments.AsNoTracking().SingleAsync(payment => payment.Id == paymentId)).Status);
        Assert.False(await db.PaymentLedgerEntries.AnyAsync(entry => entry.PaymentId == paymentId));
    }

    [Fact]
    public async Task Confirm_ExpiredSessionMarksPaymentExpired()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();
        GetFake().MarkExpired(createdBody.GetProperty("providerSessionId").GetString()!);

        var response = await PostConfirmAsync(patient, paymentId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(PaymentStatus.Expired, body.GetProperty("status").GetString());
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Contains(
            await db.AuditLogs.AsNoTracking()
                .Where(entry => entry.ResourceId == paymentId)
                .Select(entry => entry.Action)
                .ToListAsync(),
            action => action == "payment.expired");
        Assert.False(await db.PaymentLedgerEntries.AnyAsync(entry => entry.PaymentId == paymentId));
    }

    [Fact]
    public async Task PartialRefunds_UpdateStateKeepLedgerAndAuditRows()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();
        var fake = GetFake();
        fake.MarkPaid(createdBody.GetProperty("providerSessionId").GetString()!, "pay_fake_refund");
        (await PostConfirmAsync(patient, paymentId)).EnsureSuccessStatusCode();
        var staff = _factory.CreateStaffClient();
        var firstKey = Guid.NewGuid().ToString();
        var secondKey = Guid.NewGuid().ToString();

        var firstRefund = await PostRefundAsync(staff, paymentId, 10000, firstKey);

        Assert.Equal(HttpStatusCode.OK, firstRefund.StatusCode);
        var firstBody = await firstRefund.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(PaymentStatus.PartiallyRefunded, firstBody.GetProperty("status").GetString());
        Assert.Equal(10000, firstBody.GetProperty("refundedCentavos").GetInt64());
        Assert.Contains(fake.Requests, request =>
            request.Operation == "refund" && request.IdempotencyKey == firstKey);

        var replay = await PostRefundAsync(staff, paymentId, 10000, firstKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(
            10000,
            (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("refundedCentavos").GetInt64());
        Assert.Equal(1, fake.Requests.Count(request =>
            request.Operation == "refund" && request.IdempotencyKey == firstKey));

        var secondRefund = await PostRefundAsync(staff, paymentId, 40000, secondKey);

        Assert.Equal(HttpStatusCode.OK, secondRefund.StatusCode);
        var secondBody = await secondRefund.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(PaymentStatus.Refunded, secondBody.GetProperty("status").GetString());
        Assert.Equal(50000, secondBody.GetProperty("refundedCentavos").GetInt64());

        var extra = await PostRefundAsync(staff, paymentId, 1, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Conflict, extra.StatusCode);
        Assert.Equal("payment_not_refundable", await ProblemCode(extra));

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var ledger = await db.PaymentLedgerEntries.AsNoTracking()
            .Where(entry => entry.PaymentId == paymentId)
            .OrderBy(entry => entry.OccurredAtUtc)
            .ToListAsync();
        Assert.Equal(3, ledger.Count);
        Assert.Equal(0, ledger.Sum(entry => entry.AmountCentavos));
        Assert.Equal(
            [PaymentLedgerEntry.DepositPaidKind, PaymentLedgerEntry.RefundKind, PaymentLedgerEntry.RefundKind],
            ledger.Select(entry => entry.Kind).ToArray());
        Assert.Equal(
            [50000L, -10000L, -40000L],
            ledger.Select(entry => entry.AmountCentavos).ToArray());

        var audits = await db.AuditLogs.AsNoTracking()
            .Where(entry => entry.PatientId == seeded.PatientId && entry.ResourceId == paymentId)
            .ToListAsync();
        var refundAudits = audits.Where(entry => entry.Action == "payment.refunded").ToList();
        Assert.Equal(2, refundAudits.Count);
        Assert.All(refundAudits, entry =>
        {
            Assert.Equal("staff", entry.ActorRole);
            Assert.Equal("Payment", entry.ResourceType);
            Assert.DoesNotContain("@example.test", entry.Details);
        });
    }

    [Fact]
    public async Task Refund_PatientIsForbidden()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();

        var response = await PostRefundAsync(patient, paymentId, 10000, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Payment_AnotherPatientCannotViewOrConfirm()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();
        var otherPatient = _factory.CreatePatientClient(Guid.NewGuid());

        var view = await otherPatient.GetAsync($"/v1/payments/{paymentId}");
        var confirm = await PostConfirmAsync(otherPatient, paymentId);

        Assert.Equal(HttpStatusCode.NotFound, view.StatusCode);
        Assert.Equal("payment_not_found", await ProblemCode(view));
        Assert.Equal(HttpStatusCode.NotFound, confirm.StatusCode);
        Assert.Equal("payment_not_found", await ProblemCode(confirm));
    }

    [Fact]
    public async Task PaymentLedger_RejectsUpdateAndDelete()
    {
        var seeded = await SeedBookingAsync();
        var patient = _factory.CreatePatientClient(seeded.PatientId);
        var created = await PostCheckoutAsync(patient, seeded.BookingId, Guid.NewGuid().ToString());
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var paymentId = createdBody.GetProperty("id").GetGuid();
        GetFake().MarkPaid(createdBody.GetProperty("providerSessionId").GetString()!, "pay_fake_immutable");
        (await PostConfirmAsync(patient, paymentId)).EnsureSuccessStatusCode();

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var ledgerId = await db.PaymentLedgerEntries.AsNoTracking()
            .Where(entry => entry.PaymentId == paymentId)
            .Select(entry => entry.Id)
            .SingleAsync();

        var update = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync(
                """UPDATE "PaymentLedgerEntries" SET "AmountCentavos" = 1 WHERE "Id" = {0}""", ledgerId));
        var delete = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync(
                """DELETE FROM "PaymentLedgerEntries" WHERE "Id" = {0}""", ledgerId));

        Assert.Contains("append-only", update.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("append-only", delete.Message, StringComparison.OrdinalIgnoreCase);
    }

    private FakePaymentProvider GetFake()
    {
        using var scope = _factory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FakePaymentProvider>();
    }

    private async Task<Seeded> SeedBookingAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        var bookingId = ClinicId.New();
        var now = DateTime.UtcNow;
        var startsAt = now.AddDays(30);

        db.Doctors.Add(new Doctor(doctorId, "Dr Payments"));
        db.Patients.Add(new Patient(patientId, "Payment Patient", $"{patientId:N}@example.test"));
        db.Slots.Add(new Slot(slotId, doctorId, startsAt, true));
        db.Bookings.Add(new Booking(bookingId, slotId, patientId, now, startsAt));
        await db.SaveChangesAsync();
        return new Seeded(patientId, bookingId);
    }

    private static Task<HttpResponseMessage> PostCheckoutAsync(
        HttpClient client,
        Guid bookingId,
        string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/payments/checkout")
        {
            Content = JsonContent.Create(new { bookingId }),
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostConfirmAsync(HttpClient client, Guid paymentId) =>
        client.PostAsync($"/v1/payments/{paymentId}/confirm", null);

    private static Task<HttpResponseMessage> PostRefundAsync(
        HttpClient client,
        Guid paymentId,
        long amountCentavos,
        string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/payments/{paymentId}/refunds")
        {
            Content = JsonContent.Create(new { amountCentavos }),
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record Seeded(Guid PatientId, Guid BookingId);
}
