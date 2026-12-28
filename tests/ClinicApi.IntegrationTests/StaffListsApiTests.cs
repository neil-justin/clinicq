using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class StaffListsApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public StaffListsApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task StaffLists_ReturnRowsForEveryPatientAndAllSlots()
    {
        var firstPatient = await SeedPatientAsync("First Staff List", "first-list@example.test");
        var secondPatient = await SeedPatientAsync("Second Staff List", "second-list@example.test");
        await SeedPatientRowsAsync(firstPatient, count: 1);
        await SeedPatientRowsAsync(secondPatient, count: 1);
        var freeSlotId = await SeedSlotAsync(isBooked: false);
        var bookedSlotId = await SeedSlotAsync(isBooked: true);
        var staff = _factory.CreateStaffClient();

        foreach (var path in new[] { "/v1/bookings", "/v1/waitlist", "/v1/payments" })
        {
            var response = await staff.GetAsync($"{path}?page=1&pageSize=100");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")
                .EnumerateArray().ToList();
            Assert.Contains(items, item => item.GetProperty("patientId").GetGuid() == firstPatient);
            Assert.Contains(items, item => item.GetProperty("patientId").GetGuid() == secondPatient);
        }

        var slotsResponse = await staff.GetAsync("/v1/staff/slots?page=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, slotsResponse.StatusCode);
        var slots = (await slotsResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")
            .EnumerateArray().ToList();
        var freeSlot = slots.Single(item => item.GetProperty("id").GetGuid() == freeSlotId);
        var bookedSlot = slots.Single(item => item.GetProperty("id").GetGuid() == bookedSlotId);
        Assert.False(freeSlot.GetProperty("isBooked").GetBoolean());
        Assert.True(bookedSlot.GetProperty("isBooked").GetBoolean());
        var patientAttempt = await _factory.CreatePatientClient(firstPatient).GetAsync("/v1/staff/slots");
        Assert.Equal(HttpStatusCode.Forbidden, patientAttempt.StatusCode);
    }

    private async Task<Guid> SeedSlotAsync(bool isBooked)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var doctorId = ClinicId.New();
        var slotId = ClinicId.New();
        db.Doctors.Add(new Doctor(doctorId, $"Dr Slot {slotId:N}"));
        db.Slots.Add(new Slot(slotId, doctorId, DateTime.UtcNow.AddDays(90), isBooked));
        await db.SaveChangesAsync();
        return slotId;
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
}
