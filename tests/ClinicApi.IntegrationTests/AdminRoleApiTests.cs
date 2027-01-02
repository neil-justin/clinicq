using System.Net;
using System.Net.Http.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class AdminRoleApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public AdminRoleApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task AdminRole_CanUseStaffAreaEndpoints_AndIsDeniedPatientEndpoints()
    {
        var seeded = await SeedBookingAsync("Admin Scope");

        using var admin = _factory.CreateAdminClient();
        foreach (var path in new[]
                 {
                     "/v1/bookings?page=1&pageSize=100",
                     "/v1/waitlist?page=1&pageSize=100",
                     "/v1/payments?page=1&pageSize=100",
                     "/v1/staff/slots?page=1&pageSize=100",
                     "/v1/bookings/archive/jobs?page=1&pageSize=100",
                     "/v1/outbox/dead-letters?page=1&pageSize=100",
                     "/v1/payments/webhooks/dead-letters?page=1&pageSize=100",
                     "/v1/payments/cancellation-intents?page=1&pageSize=100",
                 })
        {
            var response = await admin.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var deleted = await admin.DeleteAsync($"/v1/slots/{seeded.FreeSlotId}");
        var profileAttempt = await admin.GetAsync("/v1/patients/me");
        var bookingAttempt = await admin.PostAsJsonAsync(
            "/v1/bookings", new { slotId = seeded.FreeSlotId, patientId = seeded.PatientId });

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, profileAttempt.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, bookingAttempt.StatusCode);
    }

    [Fact]
    public async Task AdminPasswordReset_IsAuditedWithAdminRole()
    {
        var email = $"admin-reset-{Guid.NewGuid():N}@example.test";
        var userId = ClinicId.New();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Users.Add(new ClinicUser(userId, email, ClinicAuth.AdminRole, null, PasswordHasher.Hash("old password value"))
            {
                EmailVerifiedAtUtc = DateTime.UtcNow,
            });
            db.AccountTokens.Add(new AccountToken
            {
                Id = ClinicId.New(),
                UserId = userId,
                Purpose = AccountTokens.ResetPasswordPurpose,
                TokenHash = AccountTokens.Hash("admin-reset-token"),
                CreatedAtUtc = DateTime.UtcNow,
                ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            });
            await db.SaveChangesAsync();
        }

        using var client = _factory.CreateClient();
        var reset = await client.PostAsJsonAsync(
            "/v1/auth/reset-password",
            new { token = "admin-reset-token", newPassword = "a brand new admin password" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        using var checkScope = _factory.CreateScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var audit = await checkDb.AuditLogs.AsNoTracking()
            .SingleAsync(entry => entry.Action == "auth.password_reset" && entry.ResourceId == userId);
        Assert.Equal(ClinicAuth.AdminRole, audit.ActorRole);
        Assert.Null(audit.PatientId);
    }

    [Fact]
    public async Task AdminBookingView_IsAuditedWithAdminRole()
    {
        var seeded = await SeedBookingAsync("Admin Audit");

        using var admin = _factory.CreateAdminClient();
        var response = await admin.GetAsync($"/v1/bookings/{seeded.BookingId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var audit = await db.AuditLogs.AsNoTracking()
            .SingleAsync(entry => entry.Action == "booking.viewed" && entry.ResourceId == seeded.BookingId);
        Assert.Equal(ClinicAuth.AdminRole, audit.ActorRole);
    }

    private async Task<SeededBooking> SeedBookingAsync(string label)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var now = DateTime.UtcNow;
        var patientId = ClinicId.New();
        var doctorId = ClinicId.New();
        var slotId = ClinicId.New();
        var freeSlotId = ClinicId.New();
        var bookingId = ClinicId.New();
        db.Patients.Add(new Patient(patientId, $"{label} Patient", $"{label.Replace(" ", "").ToLowerInvariant()}@example.test"));
        db.Doctors.Add(new Doctor(doctorId, $"Dr {label}"));
        db.Slots.Add(new Slot(slotId, doctorId, now.AddDays(30), true));
        db.Slots.Add(new Slot(freeSlotId, doctorId, now.AddDays(31), false));
        db.Bookings.Add(new Booking(bookingId, slotId, patientId, now, now.AddDays(30)));
        db.Waitlist.Add(new WaitlistEntry(ClinicId.New(), patientId, doctorId, now));
        db.Payments.Add(new Payment
        {
            Id = ClinicId.New(),
            BookingId = bookingId,
            PatientId = patientId,
            Provider = "fake",
            Status = PaymentStatus.Pending,
            AmountCentavos = 50000,
            Currency = "PHP",
            IdempotencyKey = $"admin-role-{Guid.NewGuid():N}",
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        });
        await db.SaveChangesAsync();
        return new SeededBooking(patientId, bookingId, freeSlotId);
    }

    private sealed record SeededBooking(Guid PatientId, Guid BookingId, Guid FreeSlotId);
}
