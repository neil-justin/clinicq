using System.Security.Claims;
using System.Text.Json;
using ClinicApi.Bookings;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Payments;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Patients;

/// <summary>
/// Streams a patient's personal data as NDJSON and erases it while keeping append-only audit
/// rows and financial lifecycle records linked by the pseudonymous patient id.
/// </summary>
public sealed class PatientDataLifecycle(
    ClinicDbContext db,
    ClinicReadDbContext readDb,
    BookingAbuseGuard abuse,
    ClinicTime clinicTime)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Newline = "\n"u8.ToArray();
    private const string ErasedName = "Erased patient";

    public async Task<Patient?> FindExportableAsync(Guid patientId, CancellationToken ct) =>
        await readDb.Patients.AsNoTracking()
            .SingleOrDefaultAsync(patient => patient.Id == patientId && patient.ErasedAtUtc == null, ct)
            .WaitAsync(ct);

    public async Task StreamExportAsync(Patient patient, Stream destination, CancellationToken ct)
    {
        // an export can stream a whole patient record; the interactive command timeout is too short
        readDb.Database.SetCommandTimeout(TimeSpan.FromSeconds(30));
        await WriteAsync(destination, new
        {
            type = "patient",
            patient.Id,
            patient.Name,
            patient.Email,
            patient.ErasedAtUtc,
        }, ct);

        await foreach (var booking in readDb.Bookings.AsNoTracking()
            .Where(booking => booking.PatientId == patient.Id)
            .OrderBy(booking => booking.SlotStartsAtUtc).ThenBy(booking => booking.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "booking",
                booking.Id,
                booking.SlotId,
                booking.PatientId,
                booking.CreatedAtUtc,
                booking.SlotStartsAtUtc,
                booking.Version,
            }, ct);
        }

        await foreach (var booking in readDb.BookingsArchive.AsNoTracking()
            .Where(booking => booking.PatientId == patient.Id)
            .OrderBy(booking => booking.SlotStartsAtUtc).ThenBy(booking => booking.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "archivedBooking",
                booking.Id,
                booking.SlotId,
                booking.PatientId,
                booking.CreatedAtUtc,
                booking.SlotStartsAtUtc,
                booking.ArchivedAtUtc,
            }, ct);
        }

        await foreach (var entry in readDb.Waitlist.AsNoTracking()
            .Where(entry => entry.PatientId == patient.Id)
            .OrderBy(entry => entry.CreatedAtUtc).ThenBy(entry => entry.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "waitlistEntry",
                entry.Id,
                entry.PatientId,
                entry.DoctorId,
                entry.CreatedAtUtc,
            }, ct);
        }

        await foreach (var bookingEvent in readDb.BookingEvents.AsNoTracking()
            .Where(entry => entry.PatientId == patient.Id)
            .OrderBy(entry => entry.OccurredAtUtc).ThenBy(entry => entry.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "bookingEvent",
                bookingEvent.Id,
                bookingEvent.Kind,
                bookingEvent.SlotId,
                bookingEvent.OccurredAtUtc,
            }, ct);
        }

        await foreach (var payment in readDb.Payments.AsNoTracking()
            .Where(payment => payment.PatientId == patient.Id)
            .OrderBy(payment => payment.CreatedAtUtc).ThenBy(payment => payment.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "payment",
                payment.Id,
                payment.BookingId,
                payment.PatientId,
                payment.Status,
                payment.AmountCentavos,
                payment.Currency,
                payment.RefundedCentavos,
                payment.CreatedAtUtc,
                payment.PaidAtUtc,
            }, ct);
        }

        await foreach (var entry in readDb.PaymentLedgerEntries.AsNoTracking()
            .Where(entry => entry.PatientId == patient.Id)
            .OrderBy(entry => entry.OccurredAtUtc).ThenBy(entry => entry.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "paymentLedgerEntry",
                entry.Id,
                entry.PaymentId,
                entry.BookingId,
                entry.PatientId,
                entry.Kind,
                entry.AmountCentavos,
                entry.OccurredAtUtc,
            }, ct);
        }

        await foreach (var intent in readDb.PaymentCancellationIntents.AsNoTracking()
            .Where(intent => intent.PatientId == patient.Id)
            .OrderBy(intent => intent.CreatedAtUtc).ThenBy(intent => intent.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "paymentCancellationIntent",
                intent.Id,
                intent.PaymentId,
                intent.BookingId,
                intent.PatientId,
                intent.CreatedAtUtc,
                intent.CompletedAtUtc,
                intent.DeadLetteredAtUtc,
            }, ct);
        }

        await foreach (var audit in readDb.AuditLogs.AsNoTracking()
            .Where(entry => entry.PatientId == patient.Id)
            .OrderBy(entry => entry.OccurredAtUtc).ThenBy(entry => entry.Id)
            .AsAsyncEnumerable().WithCancellation(ct))
        {
            await WriteAsync(destination, new
            {
                type = "auditEvent",
                audit.OccurredAtUtc,
                audit.ActorRole,
                audit.Action,
                audit.ResourceType,
                audit.ResourceId,
                audit.Details,
            }, ct);
        }
    }

    public async Task<bool> EraseAsync(
        Guid patientId, HttpRequest request, ClaimsPrincipal user, CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        await abuse.LockPatientAsync(patientId, ct);

        var patient = await db.Patients.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == patientId, ct)
            .WaitAsync(ct);
        if (patient is null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return false;
        }
        if (patient.ErasedAtUtc is not null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return true;
        }

        var bookings = await db.Bookings.AsNoTracking()
            .Where(booking => booking.PatientId == patientId)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var payments = await db.Payments.AsNoTracking()
            .Where(payment => payment.PatientId == patientId)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var existingIntentPaymentIds = await db.PaymentCancellationIntents.AsNoTracking()
            .Where(intent => intent.PatientId == patientId)
            .Select(intent => intent.PaymentId)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var bookingSlots = bookings.ToDictionary(booking => booking.Id, booking => booking.SlotStartsAtUtc);
        var queuedIntents = 0;
        foreach (var payment in payments)
        {
            if (existingIntentPaymentIds.Contains(payment.Id)
                || !PaymentCancellationPolicy.RequiresProviderAction(payment)
                || !bookingSlots.TryGetValue(payment.BookingId, out var slotStartsAtUtc)
                || !PaymentCancellationPolicy.Covers(slotStartsAtUtc, now))
            {
                continue;
            }

            var intent = new PaymentCancellationIntent
            {
                Id = ClinicId.New(),
                PaymentId = payment.Id,
                BookingId = payment.BookingId,
                PatientId = payment.PatientId,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                NextAttemptAtUtc = now,
            };
            db.PaymentCancellationIntents.Add(intent);
            AuditTrail.Add(
                db, request, user, now, "payment.refund_queued", "PaymentCancellationIntent",
                intent.Id, payment.PatientId,
                new { payment.Id, payment.BookingId, payment.Status });
            queuedIntents += 1;
        }

        var slotIds = bookings.Select(booking => booking.SlotId).Distinct().ToList();
        if (slotIds.Count > 0)
        {
            await db.Slots
                .Where(slot => slotIds.Contains(slot.Id) && slot.IsBooked)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(slot => slot.IsBooked, false)
                    .SetProperty(slot => slot.ReleasedAtUtc, now), ct)
                .WaitAsync(ct);
        }

        var deletedBookings = await db.Bookings
            .Where(booking => booking.PatientId == patientId)
            .ExecuteDeleteAsync(ct)
            .WaitAsync(ct);
        var deletedArchivedBookings = await db.BookingsArchive
            .Where(booking => booking.PatientId == patientId)
            .ExecuteDeleteAsync(ct)
            .WaitAsync(ct);
        var deletedWaitlistEntries = await db.Waitlist
            .Where(entry => entry.PatientId == patientId)
            .ExecuteDeleteAsync(ct)
            .WaitAsync(ct);
        var deletedBookingEvents = await db.BookingEvents
            .Where(entry => entry.PatientId == patientId)
            .ExecuteDeleteAsync(ct)
            .WaitAsync(ct);
        var deletedUsers = await db.Users
            .Where(candidate => candidate.PatientId == patientId
                || candidate.Email == patient.Email.ToLowerInvariant())
            .ExecuteDeleteAsync(ct)
            .WaitAsync(ct);

        var outboxIds = await MatchingWaitlistPayloadIdsAsync(
            db.OutboxMessages.AsNoTracking()
                .Where(message => message.Type == "waitlist.slot_opened")
                .Select(message => new WaitlistPayload(message.Id, message.Payload)),
            patientId, ct);
        var deadLetterIds = await MatchingWaitlistPayloadIdsAsync(
            db.OutboxDeadLetters.AsNoTracking()
                .Where(message => message.Type == "waitlist.slot_opened")
                .Select(message => new WaitlistPayload(message.Id, message.Payload)),
            patientId, ct);
        var deletedOutboxMessages = outboxIds.Count + deadLetterIds.Count;
        if (outboxIds.Count > 0)
        {
            await db.OutboxMessages
                .Where(message => outboxIds.Contains(message.Id))
                .ExecuteDeleteAsync(ct)
                .WaitAsync(ct);
        }
        if (deadLetterIds.Count > 0)
        {
            await db.OutboxDeadLetters
                .Where(message => deadLetterIds.Contains(message.Id))
                .ExecuteDeleteAsync(ct)
                .WaitAsync(ct);
        }

        await db.Patients
            .Where(candidate => candidate.Id == patientId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.Name, ErasedName)
                .SetProperty(candidate => candidate.Email, $"erased-{patientId:N}@erased.invalid")
                .SetProperty(candidate => candidate.ErasedAtUtc, now), ct)
            .WaitAsync(ct);

        AuditTrail.Add(
            db, request, user, now, "patient.erased", "Patient", patientId, patientId,
            new
            {
                bookings = deletedBookings,
                archivedBookings = deletedArchivedBookings,
                waitlistEntries = deletedWaitlistEntries,
                bookingEvents = deletedBookingEvents,
                users = deletedUsers,
                outboxMessages = deletedOutboxMessages,
                paymentCancellationIntents = queuedIntents,
            });

        await db.SaveChangesAsync(ct).WaitAsync(ct);
        await transaction.CommitAsync(ct).WaitAsync(ct);
        return true;
    }

    private static async Task<List<Guid>> MatchingWaitlistPayloadIdsAsync(
        IQueryable<WaitlistPayload> candidates,
        Guid patientId,
        CancellationToken ct)
    {
        var ids = new List<Guid>();
        await foreach (var candidate in candidates.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (WaitlistPayloadIsFor(candidate.Payload, patientId))
                ids.Add(candidate.Id);
        }
        return ids;
    }

    private sealed record WaitlistPayload(Guid Id, string Payload);

    private static bool WaitlistPayloadIsFor(string payload, Guid patientId)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("patientId", out var value)
                && Guid.TryParse(value.GetString(), out var parsed)
                && parsed == patientId;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task WriteAsync<T>(Stream destination, T value, CancellationToken ct)
    {
        await JsonSerializer.SerializeAsync(destination, value, JsonOptions, ct);
        await destination.WriteAsync(Newline, ct);
    }
}
