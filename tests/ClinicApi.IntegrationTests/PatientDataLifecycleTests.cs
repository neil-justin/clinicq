using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Bookings;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class PatientDataLifecycleTests : IClassFixture<ClinicApiFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ClinicApiFactory _factory;

    public PatientDataLifecycleTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Export_StreamsPatientDataSectionsAndExcludesOtherPatients()
    {
        var patientId = ClinicId.New();
        var otherPatientId = ClinicId.New();
        var bookingId = ClinicId.New();
        var archivedBookingId = ClinicId.New();
        var paymentId = ClinicId.New();
        var ledgerEntryId = ClinicId.New();
        var intentId = ClinicId.New();
        var waitlistId = ClinicId.New();
        var bookingEventId = ClinicId.New();
        var now = DateTime.UtcNow;
        var futureSlotId = ClinicId.New();
        var pastSlotId = ClinicId.New();
        var otherSlotId = ClinicId.New();
        var otherBookingId = ClinicId.New();
        var doctorId = ClinicId.New();

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Doctors.Add(new Doctor(doctorId, "Dr Export"));
            db.Patients.Add(new Patient(patientId, "Export Patient", $"export-{patientId:N}@example.test"));
            db.Patients.Add(new Patient(otherPatientId, "Other Patient", $"other-{otherPatientId:N}@example.test"));
            db.Slots.Add(new Slot(futureSlotId, doctorId, now.AddDays(10), true));
            db.Slots.Add(new Slot(pastSlotId, doctorId, now.AddDays(-400), true));
            db.Slots.Add(new Slot(otherSlotId, doctorId, now.AddDays(11), true));
            db.Bookings.Add(new Booking(bookingId, futureSlotId, patientId, now, now.AddDays(10)));
            db.BookingsArchive.Add(new ArchivedBooking
            {
                Id = archivedBookingId,
                SlotId = pastSlotId,
                PatientId = patientId,
                CreatedAtUtc = now.AddDays(-400),
                SlotStartsAtUtc = now.AddDays(-400),
                Version = 1,
                ArchivedAtUtc = now.AddDays(-30),
            });
            db.Waitlist.Add(new WaitlistEntry(waitlistId, patientId, doctorId, now.AddHours(-2)));
            db.BookingEvents.Add(new BookingEvent(
                bookingEventId, patientId, BookingAbuseGuard.BookingAttemptKind, futureSlotId, now.AddHours(-1)));
            db.Payments.Add(NewPayment(paymentId, bookingId, patientId, PaymentStatus.Paid, now));
            db.PaymentLedgerEntries.Add(new PaymentLedgerEntry(
                ledgerEntryId, paymentId, bookingId, patientId, PaymentLedgerEntry.DepositPaidKind,
                50000, "pay_export", null, now.AddMinutes(1)));
            db.PaymentCancellationIntents.Add(new PaymentCancellationIntent
            {
                Id = intentId,
                PaymentId = paymentId,
                BookingId = bookingId,
                PatientId = patientId,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                CompletedAtUtc = now.AddMinutes(2),
            });
            db.AuditLogs.Add(new AuditLog(
                ClinicId.New(), now, null, "patient", "booking.created", "Booking", bookingId, patientId,
                null, null));
            db.Bookings.Add(new Booking(otherBookingId, otherSlotId, otherPatientId, now, now.AddDays(11)));
            await db.SaveChangesAsync();
        }

        var response = await _factory.CreatePatientClient(patientId)
            .GetAsync("/v1/patients/me/export");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadAsStringAsync();
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement)
            .ToList();

        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "patient"
            && line.GetProperty("id").GetGuid() == patientId
            && line.GetProperty("email").GetString() == $"export-{patientId:N}@example.test");
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "booking"
            && line.GetProperty("id").GetGuid() == bookingId);
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "archivedBooking"
            && line.GetProperty("id").GetGuid() == archivedBookingId);
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "waitlistEntry"
            && line.GetProperty("id").GetGuid() == waitlistId);
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "bookingEvent"
            && line.GetProperty("id").GetGuid() == bookingEventId);
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "payment"
            && line.GetProperty("id").GetGuid() == paymentId);
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "paymentLedgerEntry"
            && line.GetProperty("id").GetGuid() == ledgerEntryId);
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "paymentCancellationIntent"
            && line.GetProperty("id").GetGuid() == intentId);
        Assert.Contains(lines, line => line.GetProperty("type").GetString() == "auditEvent"
            && line.GetProperty("action").GetString() == "patient.exported");
        Assert.DoesNotContain(body, otherPatientId.ToString());
        Assert.DoesNotContain(body, otherBookingId.ToString());
        Assert.DoesNotContain("Other Patient", body);
    }

    [Fact]
    public async Task Export_RequiresPatientTokenAndExistingPatient()
    {
        var response = await _factory.CreateStaffClient().GetAsync("/v1/patients/me/export");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var anonymous = await _factory.CreateClient().GetAsync("/v1/patients/me/export");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var missing = await _factory.CreatePatientClient(ClinicId.New())
            .GetAsync("/v1/patients/me/export");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("patient_not_found", await ProblemCode(missing));
    }

    [Fact]
    public async Task Erasure_ErasesPersonalDataAndRetainsFinancialAndAuditRows()
    {
        var seeded = await SeedLifecyclePatientAsync();
        var other = await SeedOtherPatientAsync();

        var response = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync("/v1/patients/me");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var patient = await db.Patients.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == seeded.PatientId);
            Assert.Equal("Erased patient", patient.Name);
            Assert.Equal($"erased-{seeded.PatientId:N}@erased.invalid", patient.Email);
            Assert.NotNull(patient.ErasedAtUtc);
            Assert.False(await db.Users.AnyAsync(user => user.PatientId == seeded.PatientId));
            Assert.False(await db.Bookings.AnyAsync(booking => booking.PatientId == seeded.PatientId));
            Assert.False(await db.BookingsArchive.AnyAsync(booking => booking.PatientId == seeded.PatientId));
            Assert.False(await db.Waitlist.AnyAsync(entry => entry.PatientId == seeded.PatientId));
            Assert.False(await db.BookingEvents.AnyAsync(entry => entry.PatientId == seeded.PatientId));
            Assert.False(await db.OutboxMessages.AnyAsync(message => message.Id == seeded.OutboxId));
            Assert.False(await db.OutboxDeadLetters.AnyAsync(message => message.Id == seeded.DeadLetterId));
            Assert.True(await db.OutboxMessages.AnyAsync(message => message.Id == other.OutboxId));
            Assert.True(await db.OutboxDeadLetters.AnyAsync(message => message.Id == other.DeadLetterId));

            var released = await db.Slots.AsNoTracking()
                .SingleAsync(slot => slot.Id == seeded.FutureSlotId);
            Assert.False(released.IsBooked);
            Assert.NotNull(released.ReleasedAtUtc);
            var pendingSlot = await db.Slots.AsNoTracking()
                .SingleAsync(slot => slot.Id == seeded.PendingSlotId);
            Assert.False(pendingSlot.IsBooked);

            Assert.True(await db.Payments.AsNoTracking().AnyAsync(payment => payment.Id == seeded.PaidPaymentId));
            Assert.True(await db.Payments.AsNoTracking().AnyAsync(payment => payment.Id == seeded.PendingPaymentId));
            Assert.True(await db.PaymentLedgerEntries.AsNoTracking()
                .AnyAsync(entry => entry.Id == seeded.LedgerEntryId));
            var intents = await db.PaymentCancellationIntents.AsNoTracking()
                .Where(intent => intent.PatientId == seeded.PatientId)
                .ToListAsync();
            Assert.Equal(2, intents.Count);
            Assert.Contains(intents, intent => intent.PaymentId == seeded.PaidPaymentId);
            Assert.Contains(intents, intent => intent.PaymentId == seeded.PendingPaymentId);
            Assert.All(intents, intent => Assert.NotNull(intent.NextAttemptAtUtc));

            var auditRows = await db.AuditLogs.AsNoTracking()
                .Where(entry => entry.PatientId == seeded.PatientId)
                .ToListAsync();
            Assert.Contains(auditRows, entry => entry.Action == "booking.created");
            var erasedAudit = Assert.Single(auditRows, entry => entry.Action == "patient.erased");
            Assert.Equal("Patient", erasedAudit.ResourceType);
            Assert.Equal("patient", erasedAudit.ActorRole);
            Assert.DoesNotContain(seeded.Email, erasedAudit.Details);
            Assert.DoesNotContain("Lifecycle Patient", erasedAudit.Details);

            Assert.True(await db.Bookings.AsNoTracking().AnyAsync(booking => booking.PatientId == other.PatientId));
            Assert.True(await db.Waitlist.AsNoTracking().AnyAsync(entry => entry.PatientId == other.PatientId));
            Assert.True(await db.Payments.AsNoTracking().AnyAsync(payment => payment.PatientId == other.PatientId));
            var otherPatient = await db.Patients.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == other.PatientId);
            Assert.Equal("Other Lifecycle Patient", otherPatient.Name);
            Assert.Null(otherPatient.ErasedAtUtc);
        }

        var exportAfterErase = await _factory.CreatePatientClient(seeded.PatientId)
            .GetAsync("/v1/patients/me/export");
        Assert.Equal(HttpStatusCode.NotFound, exportAfterErase.StatusCode);

        var bookingAfterErase = await PostBookingAsync(seeded.PatientId, seeded.FutureSlotId);
        Assert.Equal(HttpStatusCode.NotFound, bookingAfterErase.StatusCode);
        Assert.Equal("patient_not_found", await ProblemCode(bookingAfterErase));

        var waitlistAfterErase = await _factory.CreatePatientClient(seeded.PatientId)
            .PostAsJsonAsync("/v1/waitlist", new { patientId = seeded.PatientId, doctorId = seeded.DoctorId });
        Assert.Equal(HttpStatusCode.NotFound, waitlistAfterErase.StatusCode);

        var repeated = await _factory.CreatePatientClient(seeded.PatientId)
            .DeleteAsync("/v1/patients/me");
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.Equal(1, await db.AuditLogs.AsNoTracking()
                .CountAsync(entry => entry.PatientId == seeded.PatientId && entry.Action == "patient.erased"));
            Assert.Equal(2, await db.PaymentCancellationIntents.AsNoTracking()
                .CountAsync(intent => intent.PatientId == seeded.PatientId));
        }
    }

    [Fact]
    public async Task Erasure_DoesNotQueueRefundForPastBooking()
    {
        var patientId = ClinicId.New();
        var doctorId = ClinicId.New();
        var slotId = ClinicId.New();
        var bookingId = ClinicId.New();
        var paymentId = ClinicId.New();
        var now = DateTime.UtcNow;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Doctors.Add(new Doctor(doctorId, "Dr Past"));
            db.Patients.Add(new Patient(patientId, "Past Patient", $"past-{patientId:N}@example.test"));
            db.Slots.Add(new Slot(slotId, doctorId, now.AddDays(-1), true));
            db.Bookings.Add(new Booking(bookingId, slotId, patientId, now.AddDays(-2), now.AddDays(-1)));
            db.Payments.Add(NewPayment(paymentId, bookingId, patientId, PaymentStatus.Paid, now.AddDays(-2)));
            await BookingPartitions.EnsureMonthAsync(db, now.AddDays(-1));
            await db.SaveChangesAsync();
        }

        var response = await _factory.CreatePatientClient(patientId).DeleteAsync("/v1/patients/me");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            Assert.False(await db.Bookings.AnyAsync(booking => booking.PatientId == patientId));
            Assert.True(await db.Payments.AsNoTracking().AnyAsync(payment => payment.Id == paymentId));
            Assert.False(await db.PaymentCancellationIntents.AnyAsync(intent => intent.PatientId == patientId));
        }
    }

    [Fact]
    public async Task Erasure_RequiresPatientToken()
    {
        var staff = await _factory.CreateStaffClient().DeleteAsync("/v1/patients/me");
        Assert.Equal(HttpStatusCode.Forbidden, staff.StatusCode);

        var anonymous = await _factory.CreateClient().DeleteAsync("/v1/patients/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Erasure_RevokesIssuedTokensAndLogin()
    {
        var patientId = ClinicId.New();
        var email = $"login-{patientId:N}@example.test";
        const string password = "correct horse battery staple";
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Patients.Add(new Patient(patientId, "Login Patient", email));
            db.Users.Add(new ClinicUser(
                ClinicId.New(), email, ClinicAuth.PatientRole, patientId,
                PasswordHasher.Hash(password))
            { EmailVerifiedAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var anonymous = _factory.CreateClient();
        var issued = await anonymous.PostAsJsonAsync("/v1/auth/token", new { email, password });
        issued.EnsureSuccessStatusCode();
        var token = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1/patients/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/patients/me/export")).StatusCode);

        var loginAgain = await anonymous.PostAsJsonAsync("/v1/auth/token", new { email, password });
        Assert.Equal(HttpStatusCode.Unauthorized, loginAgain.StatusCode);
    }

    private async Task<SeededLifecycle> SeedLifecyclePatientAsync()
    {
        var now = DateTime.UtcNow;
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        var pendingSlotId = ClinicId.New();
        var archivedSlotId = ClinicId.New();
        var bookingId = ClinicId.New();
        var pendingBookingId = ClinicId.New();
        var archivedBookingId = ClinicId.New();
        var waitlistId = ClinicId.New();
        var bookingEventId = ClinicId.New();
        var userId = ClinicId.New();
        var outboxId = ClinicId.New();
        var deadLetterId = ClinicId.New();
        var paidPaymentId = ClinicId.New();
        var pendingPaymentId = ClinicId.New();
        var ledgerEntryId = ClinicId.New();
        var email = $"lifecycle-{patientId:N}@example.test";
        const string name = "Lifecycle Patient";
        var notification = new
        {
            patientId,
            email,
            patientName = name,
            doctorName = "Dr Lifecycle",
            slotStartsAtUtc = now.AddDays(10),
        };

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Doctors.Add(new Doctor(doctorId, "Dr Lifecycle"));
            db.Patients.Add(new Patient(patientId, name, email));
            db.Users.Add(new ClinicUser(
                userId, email, ClinicAuth.PatientRole, patientId,
                PasswordHasher.Hash("password"))
            { EmailVerifiedAtUtc = DateTime.UtcNow });
            db.Slots.Add(new Slot(slotId, doctorId, now.AddDays(10), true));
            db.Slots.Add(new Slot(pendingSlotId, doctorId, now.AddDays(20), true));
            db.Slots.Add(new Slot(archivedSlotId, doctorId, now.AddDays(-400), true));
            db.Bookings.Add(new Booking(bookingId, slotId, patientId, now, now.AddDays(10)));
            db.Bookings.Add(new Booking(pendingBookingId, pendingSlotId, patientId, now, now.AddDays(20)));
            db.BookingsArchive.Add(new ArchivedBooking
            {
                Id = archivedBookingId,
                SlotId = archivedSlotId,
                PatientId = patientId,
                CreatedAtUtc = now.AddDays(-400),
                SlotStartsAtUtc = now.AddDays(-400),
                Version = 1,
                ArchivedAtUtc = now.AddDays(-30),
            });
            db.Waitlist.Add(new WaitlistEntry(waitlistId, patientId, doctorId, now.AddHours(-1)));
            db.BookingEvents.Add(new BookingEvent(
                bookingEventId, patientId, BookingAbuseGuard.BookingAttemptKind, slotId, now.AddMinutes(-5)));
            db.Payments.Add(NewPayment(paidPaymentId, bookingId, patientId, PaymentStatus.Paid, now));
            db.Payments.Add(NewPayment(pendingPaymentId, pendingBookingId, patientId, PaymentStatus.Pending, now));
            db.PaymentLedgerEntries.Add(new PaymentLedgerEntry(
                ledgerEntryId, paidPaymentId, bookingId, patientId, PaymentLedgerEntry.DepositPaidKind,
                50000, "pay_lifecycle", null, now.AddMinutes(1)));
            db.OutboxMessages.Add(new OutboxMessage(
                outboxId, "waitlist.slot_opened", JsonSerializer.Serialize(notification, JsonOptions), now));
            db.OutboxDeadLetters.Add(new OutboxDeadLetter(
                deadLetterId, "waitlist.slot_opened", JsonSerializer.Serialize(notification, JsonOptions),
                3, now, "failed", null));
            db.AuditLogs.Add(new AuditLog(
                ClinicId.New(), now, userId, "patient", "booking.created", "Booking", bookingId, patientId,
                null, null));
            await db.SaveChangesAsync();
        }

        return new SeededLifecycle(
            patientId, email, doctorId, slotId, pendingSlotId, paidPaymentId, pendingPaymentId,
            ledgerEntryId, outboxId, deadLetterId);
    }

    private async Task<OtherPatient> SeedOtherPatientAsync()
    {
        var now = DateTime.UtcNow;
        var doctorId = ClinicId.New();
        var patientId = ClinicId.New();
        var slotId = ClinicId.New();
        var bookingId = ClinicId.New();
        var paymentId = ClinicId.New();
        var waitlistId = ClinicId.New();
        var outboxId = ClinicId.New();
        var deadLetterId = ClinicId.New();
        var notification = new
        {
            patientId,
            email = $"other-{patientId:N}@example.test",
            patientName = "Other Lifecycle Patient",
            doctorName = "Dr Other",
            slotStartsAtUtc = now.AddDays(12),
        };
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Doctors.Add(new Doctor(doctorId, "Dr Other"));
            db.Patients.Add(new Patient(patientId, "Other Lifecycle Patient", $"other-{patientId:N}@example.test"));
            db.Slots.Add(new Slot(slotId, doctorId, now.AddDays(12), true));
            db.Bookings.Add(new Booking(bookingId, slotId, patientId, now, now.AddDays(12)));
            db.Waitlist.Add(new WaitlistEntry(waitlistId, patientId, doctorId, now));
            db.Payments.Add(NewPayment(paymentId, bookingId, patientId, PaymentStatus.Paid, now));
            db.OutboxMessages.Add(new OutboxMessage(
                outboxId, "waitlist.slot_opened", JsonSerializer.Serialize(notification, JsonOptions), now));
            db.OutboxDeadLetters.Add(new OutboxDeadLetter(
                deadLetterId, "waitlist.slot_opened", JsonSerializer.Serialize(notification, JsonOptions),
                2, now, "failed", null));
            await db.SaveChangesAsync();
        }

        return new OtherPatient(patientId, outboxId, deadLetterId);
    }

    private static Payment NewPayment(
        Guid paymentId, Guid bookingId, Guid patientId, string status, DateTime now) =>
        new()
        {
            Id = paymentId,
            BookingId = bookingId,
            PatientId = patientId,
            Provider = "fake",
            Status = status,
            AmountCentavos = 50000,
            Currency = Money.Php,
            RefundedCentavos = 0,
            IdempotencyKey = Guid.NewGuid().ToString(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            PaidAtUtc = status == PaymentStatus.Paid ? now : null,
        };

    private Task<HttpResponseMessage> PostBookingAsync(Guid patientId, Guid slotId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/bookings")
        {
            Content = JsonContent.Create(new { slotId, patientId }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return _factory.CreatePatientClient(patientId).SendAsync(request);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        return problem.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record SeededLifecycle(
        Guid PatientId,
        string Email,
        Guid DoctorId,
        Guid FutureSlotId,
        Guid PendingSlotId,
        Guid PaidPaymentId,
        Guid PendingPaymentId,
        Guid LedgerEntryId,
        Guid OutboxId,
        Guid DeadLetterId);

    private sealed record OtherPatient(Guid PatientId, Guid OutboxId, Guid DeadLetterId);
}
