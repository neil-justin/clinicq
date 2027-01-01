using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class StaffRecoveryApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public StaffRecoveryApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task StaffDelete_RemovesUnbookedSlotAndInvalidatesCache_ButRefusesBooked()
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(120));
        var dateText = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var doctorId = ClinicId.New();
        var freeSlotId = ClinicId.New();
        var bookedSlotId = ClinicId.New();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Doctors.Add(new Doctor(doctorId, $"Dr Delete {doctorId:N}"));
            var start = date.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc);
            db.Slots.Add(new Slot(freeSlotId, doctorId, start, false));
            db.Slots.Add(new Slot(bookedSlotId, doctorId, start.AddHours(1), true));
            await db.SaveChangesAsync();
        }
        var staff = _factory.CreateStaffClient();
        var anonymous = _factory.CreateClient();

        var warmed = await anonymous.GetAsync($"/v1/slots?date={dateText}&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, warmed.StatusCode);
        Assert.Contains(freeSlotId.ToString(), await warmed.Content.ReadAsStringAsync());

        var deleted = await staff.DeleteAsync($"/v1/slots/{freeSlotId}");
        var afterDelete = await anonymous.GetAsync($"/v1/slots?date={dateText}&pageSize=100");
        var bookedAttempt = await staff.DeleteAsync($"/v1/slots/{bookedSlotId}");
        var missingAttempt = await staff.DeleteAsync($"/v1/slots/{Guid.NewGuid()}");
        var patientAttempt = await _factory.CreatePatientClient(Guid.NewGuid()).DeleteAsync($"/v1/slots/{bookedSlotId}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.True(deleted.Headers.TryGetValues("X-Slot-Version", out var versions));
        Assert.True(long.TryParse(versions!.Single(), out var version) && version > 0);
        Assert.Equal(HttpStatusCode.OK, afterDelete.StatusCode);
        Assert.DoesNotContain(freeSlotId.ToString(), await afterDelete.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, bookedAttempt.StatusCode);
        Assert.Equal("slot_booked", await ProblemCode(bookedAttempt));
        Assert.Equal(HttpStatusCode.NotFound, missingAttempt.StatusCode);
        Assert.Equal("slot_not_found", await ProblemCode(missingAttempt));
        Assert.Equal(HttpStatusCode.Forbidden, patientAttempt.StatusCode);
    }

    [Fact]
    public async Task StaffRecoveryLists_ReturnArchiveJobsAndDeadLetters()
    {
        var seeded = await SeedRecoveryRowsAsync();
        var staff = _factory.CreateStaffClient();

        var archiveResponse = await staff.GetAsync("/v1/bookings/archive/jobs?page=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, archiveResponse.StatusCode);
        var archiveJob = (await archiveResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == seeded.ArchiveJobId);
        Assert.Equal("failed", archiveJob.GetProperty("status").GetString());

        var deadLettersResponse = await staff.GetAsync("/v1/outbox/dead-letters?page=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, deadLettersResponse.StatusCode);
        var deadLetter = (await deadLettersResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == seeded.OutboxDeadLetterId);
        Assert.Equal("waitlist.slot_opened", deadLetter.GetProperty("type").GetString());
        Assert.Equal(5, deadLetter.GetProperty("attempts").GetInt32());
        Assert.False(deadLetter.TryGetProperty("payload", out _));

        var webhookResponse = await staff.GetAsync("/v1/payments/webhooks/dead-letters?page=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, webhookResponse.StatusCode);
        var webhook = (await webhookResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == seeded.WebhookDeadLetterId);
        Assert.Equal("evt_dead_1", webhook.GetProperty("eventId").GetString());
        Assert.Equal("dead letter test", webhook.GetProperty("lastError").GetString());

        var intentResponse = await staff.GetAsync("/v1/payments/cancellation-intents?page=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, intentResponse.StatusCode);
        var intent = (await intentResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == seeded.CancellationIntentId);
        Assert.Equal(4, intent.GetProperty("attempts").GetInt32());
        Assert.Equal("refund failed test", intent.GetProperty("lastError").GetString());

        foreach (var path in new[]
                 {
                     "/v1/bookings/archive/jobs",
                     "/v1/outbox/dead-letters",
                     "/v1/payments/webhooks/dead-letters",
                     "/v1/payments/cancellation-intents",
                 })
        {
            var anonymousAttempt = await _factory.CreateClient().GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousAttempt.StatusCode);
        }
    }

    private async Task<RecoverySeeded> SeedRecoveryRowsAsync()
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var now = DateTime.UtcNow;
        var archiveJobId = ClinicId.New();
        var outboxDeadLetterId = ClinicId.New();
        var webhookDeadLetterId = ClinicId.New();
        var paymentId = ClinicId.New();
        var cancellationIntentId = ClinicId.New();
        db.BookingArchiveJobs.Add(new BookingArchiveJob
        {
            Id = archiveJobId,
            MonthStartUtc = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = BookingArchiveStatus.Failed,
            RequestedAtUtc = now,
            Error = "archive failed test",
        });
        db.OutboxDeadLetters.Add(new OutboxDeadLetter(
            outboxDeadLetterId,
            "waitlist.slot_opened",
            "{\"email\":\"private@example.test\"}",
            5,
            now,
            "mailjet down",
            null));
        db.PaymentWebhookEvents.Add(new PaymentWebhookEvent
        {
            Id = webhookDeadLetterId,
            Provider = "fake",
            EventId = "evt_dead_1",
            EventType = ProviderWebhookEventTypes.PaymentPaid,
            PayloadHash = "hash",
            ReceivedAtUtc = now,
            DeadLetteredAtUtc = now,
            Attempts = 5,
            LastError = "dead letter test",
        });
        db.Payments.Add(new Payment
        {
            Id = paymentId,
            BookingId = ClinicId.New(),
            PatientId = ClinicId.New(),
            Provider = "fake",
            Status = PaymentStatus.Paid,
            AmountCentavos = 50000,
            Currency = "PHP",
            IdempotencyKey = $"seed-{Guid.NewGuid():N}",
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        });
        db.PaymentCancellationIntents.Add(new PaymentCancellationIntent
        {
            Id = cancellationIntentId,
            PaymentId = paymentId,
            BookingId = ClinicId.New(),
            PatientId = ClinicId.New(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            DeadLetteredAtUtc = now,
            Attempts = 4,
            LastError = "refund failed test",
        });
        await db.SaveChangesAsync();
        return new RecoverySeeded(archiveJobId, outboxDeadLetterId, webhookDeadLetterId, cancellationIntentId);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record RecoverySeeded(
        Guid ArchiveJobId,
        Guid OutboxDeadLetterId,
        Guid WebhookDeadLetterId,
        Guid CancellationIntentId);
}
