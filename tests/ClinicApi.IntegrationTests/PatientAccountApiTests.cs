using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class PatientAccountApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public PatientAccountApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task PatientProfile_ReturnsOwnRecord_AndRejectsStaff()
    {
        var patientId = await SeedPatientAsync("Profile Patient", "profile@example.test");
        var patient = _factory.CreatePatientClient(patientId);
        var staff = _factory.CreateStaffClient();
        var anonymous = _factory.CreateClient();

        var profile = await patient.GetAsync("/v1/patients/me");
        var staffAttempt = await staff.GetAsync("/v1/patients/me");
        var anonymousAttempt = await anonymous.GetAsync("/v1/patients/me");

        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        var body = await profile.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(patientId, body.GetProperty("id").GetGuid());
        Assert.Equal("Profile Patient", body.GetProperty("name").GetString());
        Assert.Equal("profile@example.test", body.GetProperty("email").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, staffAttempt.StatusCode);
        Assert.Equal("forbidden", await ProblemCode(staffAttempt));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousAttempt.StatusCode);
        Assert.Equal("unauthenticated", await ProblemCode(anonymousAttempt));
    }

    [Fact]
    public async Task PatientLists_ReturnOnlyOwnRowsInStablePages()
    {
        var patientId = await SeedPatientAsync("List Patient", "list@example.test");
        var otherPatientId = await SeedPatientAsync("Other Patient", "other@example.test");
        await SeedPatientRowsAsync(patientId, count: 2);
        await SeedPatientRowsAsync(otherPatientId, count: 1);
        var patient = _factory.CreatePatientClient(patientId);

        foreach (var path in new[] { "/v1/bookings", "/v1/waitlist", "/v1/payments" })
        {
            var firstResponse = await patient.GetAsync($"{path}?page=1&pageSize=1");
            var secondResponse = await patient.GetAsync($"{path}?page=2&pageSize=1");

            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
            Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
            var first = await firstResponse.Content.ReadFromJsonAsync<JsonElement>();
            var second = await secondResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, first.GetProperty("total").GetInt32());
            Assert.Equal(2, second.GetProperty("total").GetInt32());
            Assert.Equal(1, first.GetProperty("items").GetArrayLength());
            Assert.Equal(1, second.GetProperty("items").GetArrayLength());
            Assert.Equal(patientId, first.GetProperty("items")[0].GetProperty("patientId").GetGuid());
            Assert.Equal(patientId, second.GetProperty("items")[0].GetProperty("patientId").GetGuid());
            Assert.NotEqual(
                first.GetProperty("items")[0].GetProperty("id").GetGuid(),
                second.GetProperty("items")[0].GetProperty("id").GetGuid());
        }

        var invalid = await patient.GetAsync("/v1/bookings?pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("invalid_pagination", await ProblemCode(invalid));
    }

    private async Task<Guid> SeedPatientAsync(string name, string email)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var patientId = ClinicId.New();
        db.Patients.Add(new Patient(patientId, name, email));
        await db.SaveChangesAsync();
        return patientId;
    }

    private async Task SeedPatientRowsAsync(Guid patientId, int count)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, $"Dr {patientId:N}"));
        var start = DateTime.UtcNow.AddDays(60);
        for (var index = 0; index < count; index++)
        {
            var slotId = ClinicId.New();
            var bookingId = ClinicId.New();
            var createdAt = start.AddMinutes(index);
            db.Slots.Add(new Slot(slotId, doctorId, start.AddHours(index), true));
            db.Bookings.Add(new Booking(bookingId, slotId, patientId, createdAt, start.AddHours(index)));
            db.Waitlist.Add(new WaitlistEntry(ClinicId.New(), patientId, doctorId, createdAt));
            db.Payments.Add(new Payment
            {
                Id = ClinicId.New(),
                BookingId = bookingId,
                PatientId = patientId,
                Provider = "fake",
                Status = PaymentStatus.Pending,
                AmountCentavos = 50000,
                Currency = "PHP",
                IdempotencyKey = $"seed-{Guid.NewGuid():N}",
                CreatedAtUtc = createdAt,
                UpdatedAtUtc = createdAt,
            });
        }
        await db.SaveChangesAsync();
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
