using ClinicApi.Platform;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClinicApi.Api;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Payments;
using ClinicApi.Security;
using ClinicApi.Slots;
using ClinicApi.Waitlist;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Bookings;

internal static class BookingEndpoints
{
    public static RouteGroupBuilder MapBookingEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/bookings", CreateBookingAsync)
            .Accepts<BookingRequest>("application/json")
            .Produces<BookingResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireAuthorization(ClinicAuth.PatientSelfPolicy);
        v1.MapGet("/bookings", ListBookingsAsync)
            .Produces<PagedResponse<BookingListItemResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization();
        v1.MapGet("/bookings/{id:guid}", GetBookingAsync)
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
        v1.MapPatch("/bookings/{id:guid}", RescheduleBookingAsync)
            .Accepts<BookingRescheduleRequest>("application/json")
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireAuthorization();
        v1.MapDelete("/bookings/{id:guid}", CancelBookingAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireAuthorization();
        v1.MapPost("/bookings/archive", StartBookingArchiveAsync)
            .Produces<BookingArchiveStartResponse>(StatusCodes.Status202Accepted)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapGet("/bookings/archive/jobs", ListBookingArchiveJobsAsync)
            .Produces<PagedResponse<BookingArchiveJobResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapGet("/bookings/archive/jobs/{id:guid}", GetBookingArchiveJobAsync)
            .Produces<BookingArchiveJobResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        return v1;
    }

    private static async Task<IResult> ListBookingsAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.Bookings.AsNoTracking();
        if (!CanAccessClinicOperations(user))
        {
            if (PatientId(user) is not { } patientId)
                return Problem(403, "forbidden", "Only the patient or staff can list bookings.");
            query = query.Where(booking => booking.PatientId == patientId);
        }

        var now = clinicTime.UtcNow;
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var rows = await query
            .OrderBy(booking => booking.SlotStartsAtUtc < now)
            .ThenBy(booking => booking.SlotStartsAtUtc >= now ? booking.SlotStartsAtUtc : DateTime.MaxValue)
            .ThenByDescending(booking => booking.SlotStartsAtUtc)
            .ThenBy(booking => booking.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(booking => new BookingListItemResponse(
                booking.Id,
                booking.SlotId,
                booking.PatientId,
                booking.CreatedAtUtc,
                booking.SlotStartsAtUtc,
                booking.Version,
                "",
                ""))
            .ToListAsync(ct)
            .WaitAsync(ct);
        var patientIds = rows.Select(row => row.PatientId).Distinct().ToList();
        var patientNames = await db.Patients.AsNoTracking()
            .Where(patient => patientIds.Contains(patient.Id))
            .Select(patient => new { patient.Id, patient.Name })
            .ToDictionaryAsync(patient => patient.Id, patient => patient.Name, ct)
            .WaitAsync(ct);
        var slotIds = rows.Select(row => row.SlotId).Distinct().ToList();
        var doctorNames = await (
                from slot in db.Slots.AsNoTracking()
                join doctor in db.Doctors.AsNoTracking() on slot.DoctorId equals doctor.Id
                where slotIds.Contains(slot.Id)
                select new { slot.Id, DoctorName = doctor.FullName })
            .ToDictionaryAsync(item => item.Id, item => item.DoctorName, ct)
            .WaitAsync(ct);
        var items = rows.Select(row => row with
        {
            PatientName = patientNames.GetValueOrDefault(row.PatientId, "Patient"),
            DoctorName = doctorNames.GetValueOrDefault(row.SlotId, "Clinic doctor"),
        }).ToList();
        return Results.Json(new PagedResponse<BookingListItemResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> GetBookingAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        ClinicDbContext writeDb,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == id, ct)
            .WaitAsync(ct);
        if (booking is null || (!CanAccessClinicOperations(user) && booking.PatientId != PatientId(user)))
            return Problem(404, "booking_not_found", "No booking with that id.");
        AuditTrail.Add(
            writeDb, request, user, clinicTime.UtcNow, "booking.viewed", "Booking", booking.Id, booking.PatientId);
        await writeDb.SaveChangesAsync(ct).WaitAsync(ct);
        request.HttpContext.Response.Headers.ETag = FormatETag(booking.Version);
        return Results.Json(
            new BookingResponse(booking.Id, booking.SlotId, booking.PatientId, booking.CreatedAtUtc),
            JsonOptions);
    }

    private static async Task<IResult> RescheduleBookingAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        SlotSearchCache cache,
        ClinicTime clinicTime,
        BookingAbuseGuard abuse,
        CancellationToken ct)
    {
        BookingRescheduleRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<BookingRescheduleRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.SlotId == Guid.Empty)
            return Problem(400, "invalid_body", "Body must contain slotId.");
        var newSlotId = parsed.SlotId;
        var ifMatch = request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(ifMatch))
            return Problem(428, "precondition_required", "Send If-Match with the booking ETag.");
        if (!TryParseIfMatch(ifMatch, out var expectedVersion))
            return Problem(400, "invalid_if_match", "If-Match must be the booking ETag.");

        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == id, ct)
            .WaitAsync(ct);
        if (booking is null || (!CanAccessClinicOperations(user) && booking.PatientId != PatientId(user)))
            return Problem(404, "booking_not_found", "No booking with that id.");
        if (booking.SlotId == newSlotId)
            return Problem(400, "same_slot", "The booking is already on that slot.");
        var targetSlot = await db.Slots.AsNoTracking()
            .SingleOrDefaultAsync(slot => slot.Id == newSlotId, ct)
            .WaitAsync(ct);
        if (targetSlot is null)
            return Problem(404, "slot_not_found", "No slot with that id.");

        if (!CanAccessClinicOperations(user))
        {
            var attemptDenial = await abuse.RecordBookingAttemptAsync(booking.PatientId, newSlotId, ct);
            if (attemptDenial is not null)
                return Deny(request, attemptDenial);
        }

        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            try
            {
                var now = clinicTime.UtcNow;
                await abuse.LockPatientAsync(booking.PatientId, ct);
                var currentTarget = await db.Slots.AsNoTracking()
                    .SingleAsync(slot => slot.Id == newSlotId, ct)
                    .WaitAsync(ct);
                if (currentTarget.StartsAtUtc > now
                    && await abuse.IsAtActiveBookingLimitAsync(booking.PatientId, id, ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "booking_limit_reached", "This patient already has the maximum number of active bookings.");
                }

                if (await db.Bookings.AsNoTracking().AnyAsync(
                        existing => existing.PatientId == booking.PatientId
                            && existing.Id != id
                            && existing.SlotStartsAtUtc == currentTarget.StartsAtUtc, ct)
                        .WaitAsync(ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "booking_time_conflict", "This patient already has an appointment at that time.");
                }

                var holdDenial = await abuse.CheckReleasedSlotHoldAsync(currentTarget, booking.PatientId, ct);
                if (holdDenial is not null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Deny(request, holdDenial);
                }

                var claimed = await db.Slots
                    .Where(slot => slot.Id == newSlotId && !slot.IsBooked)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(slot => slot.IsBooked, true)
                        .SetProperty(slot => slot.ReleasedAtUtc, (DateTime?)null), ct)
                    .WaitAsync(ct);
                if (claimed == 0)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "slot_unavailable", "That slot is already booked.");
                }

                var updated = await db.Bookings
                    .Where(existing => existing.Id == id && existing.Version == expectedVersion)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(existing => existing.SlotId, newSlotId)
                        .SetProperty(existing => existing.SlotStartsAtUtc, currentTarget.StartsAtUtc)
                        .SetProperty(existing => existing.Version, existing => existing.Version + 1), ct)
                    .WaitAsync(ct);
                if (updated == 0)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(412, "version_mismatch", "The booking changed. Fetch it and retry.");
                }

                await db.Slots
                    .Where(slot => slot.Id == booking.SlotId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(slot => slot.IsBooked, false)
                        .SetProperty(slot => slot.ReleasedAtUtc, now), ct)
                    .WaitAsync(ct);
                AuditTrail.Add(
                    db, request, user, now, "booking.rescheduled", "Booking", id, booking.PatientId,
                    new { oldSlotId = booking.SlotId, newSlotId });
                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);

                request.HttpContext.Response.Headers.ETag = FormatETag(expectedVersion + 1);
                request.HttpContext.Response.Headers["X-Slot-Version"] =
                    (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);
                return Results.Json(
                    new BookingResponse(id, newSlotId, booking.PatientId, booking.CreatedAtUtc),
                    JsonOptions);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(409, "slot_unavailable", "That slot is already booked.");
            }
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private static async Task<IResult> CreateBookingAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        SlotSearchCache cache,
        ClinicTime clinicTime,
        BookingAbuseGuard abuse,
        CancellationToken ct)
    {
        var key = request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key))
            return Problem(400, "missing_idempotency_key", "Send an Idempotency-Key header.");

        BookingRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<BookingRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.SlotId == Guid.Empty || parsed.PatientId == Guid.Empty)
            return Problem(400, "invalid_body", "Body must contain slotId and patientId.");
        if (parsed.PatientId != PatientId(user))
            return Problem(403, "forbidden", "Bookings can only be created for the authenticated patient.");
        var body = parsed;

        var hash = RequestHash(body);
        var existing = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(record => record.Key == key, ct)
            .WaitAsync(ct);
        if (existing is not null)
            return Replay(existing, hash);

        var attemptDenial = await abuse.RecordBookingAttemptAsync(body.PatientId, body.SlotId, ct);
        if (attemptDenial is not null)
            return Deny(request, attemptDenial);

        var slot = await db.Slots.AsNoTracking()
            .SingleOrDefaultAsync(slot => slot.Id == body.SlotId, ct)
            .WaitAsync(ct);
        if (slot is null)
            return Problem(404, "slot_not_found", "No slot with that id.");

        var patientExists = await db.Patients.AnyAsync(
            patient => patient.Id == body.PatientId && patient.ErasedAtUtc == null, ct).WaitAsync(ct);
        if (!patientExists)
            return Problem(404, "patient_not_found", "No patient with that id.");

        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            try
            {
                await abuse.LockPatientAsync(body.PatientId, ct);
                if (await abuse.IsAtActiveBookingLimitAsync(body.PatientId, null, ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "booking_limit_reached", "This patient already has the maximum number of active bookings.");
                }

                var currentSlot = await db.Slots.AsNoTracking()
                    .SingleAsync(slot => slot.Id == body.SlotId, ct)
                    .WaitAsync(ct);
                if (currentSlot.IsBooked)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "slot_unavailable", "That slot is already booked.");
                }
                if (await db.Bookings.AsNoTracking().AnyAsync(
                        existing => existing.PatientId == body.PatientId
                            && existing.SlotStartsAtUtc == currentSlot.StartsAtUtc, ct)
                        .WaitAsync(ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "booking_time_conflict", "This patient already has an appointment at that time.");
                }

                var holdDenial = await abuse.CheckReleasedSlotHoldAsync(currentSlot, body.PatientId, ct);
                if (holdDenial is not null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Deny(request, holdDenial);
                }

                var claimed = await db.Slots
                    .Where(slot => slot.Id == body.SlotId && !slot.IsBooked)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(slot => slot.IsBooked, true)
                        .SetProperty(slot => slot.ReleasedAtUtc, (DateTime?)null), ct)
                    .WaitAsync(ct);
                if (claimed == 0)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "slot_unavailable", "That slot is already booked.");
                }

                var now = clinicTime.UtcNow;
                var booking = new Booking(
                    ClinicId.New(), body.SlotId, body.PatientId, now, currentSlot.StartsAtUtc);
                db.Bookings.Add(booking);

                var response = new BookingResponse(booking.Id, booking.SlotId, booking.PatientId, booking.CreatedAtUtc);
                var json = JsonSerializer.Serialize(response, JsonOptions);
                db.IdempotencyRecords.Add(
                    new IdempotencyRecord(ClinicId.New(), key, hash, 201, json, now));
                AuditTrail.Add(
                    db, request, user, now, "booking.created", "Booking", booking.Id, booking.PatientId,
                    new { booking.SlotId });

                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);
                ClinicMetrics.BookingsCreated.Add(1);
                request.HttpContext.Response.Headers.ETag = FormatETag(booking.Version);
                request.HttpContext.Response.Headers["X-Slot-Version"] =
                    (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);

                return Results.Json(response, JsonOptions, statusCode: 201);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);

                if (violation.ConstraintName == "IX_IdempotencyRecords_Key")
                {
                    var seen = await db.IdempotencyRecords.AsNoTracking()
                        .SingleOrDefaultAsync(record => record.Key == key, ct)
                        .WaitAsync(ct);
                    return seen is not null
                        ? Replay(seen, hash)
                        : Problem(409, "idempotency_conflict", "Retry the request.");
                }

                return Problem(409, "slot_unavailable", "That slot is already booked.");
            }
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private static async Task<IResult> CancelBookingAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        SlotSearchCache cache,
        ClinicTime clinicTime,
        BookingAbuseGuard abuse,
        CancellationToken ct)
    {
        var traceParent = request.Headers["traceparent"].ToString();
        if (string.IsNullOrWhiteSpace(traceParent))
            traceParent = Activity.Current?.Id;
        if (string.IsNullOrWhiteSpace(traceParent))
            traceParent = null;

        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.Id == id, ct)
            .WaitAsync(ct);
        if (booking is null || (!CanAccessClinicOperations(user) && booking.PatientId != PatientId(user)))
            return Problem(404, "booking_not_found", "No booking with that id.");

        if (!CanAccessClinicOperations(user))
        {
            var cancellationDenial = await abuse.RecordCancellationAsync(booking.PatientId, booking.SlotId, ct);
            if (cancellationDenial is not null)
                return Deny(request, cancellationDenial);
        }

        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        try
        {
            await PaymentLocks.LockBookingForPaymentAsync(db, id, ct);
            var deleted = await db.Bookings
                .Where(existing => existing.Id == id && existing.SlotStartsAtUtc == booking.SlotStartsAtUtc)
                .ExecuteDeleteAsync(ct)
                .WaitAsync(ct);
            if (deleted == 0)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(404, "booking_not_found", "No booking with that id.");
            }

            var slot = await db.Slots.AsNoTracking()
                .SingleAsync(slot => slot.Id == booking.SlotId, ct)
                .WaitAsync(ct);
            await db.Slots
                .Where(existing => existing.Id == booking.SlotId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(existing => existing.IsBooked, false)
                    .SetProperty(existing => existing.ReleasedAtUtc, now), ct)
                .WaitAsync(ct);

            var doctorName = await db.Doctors.AsNoTracking()
                .Where(doctor => doctor.Id == slot.DoctorId)
                .Select(doctor => doctor.FullName ?? "Doctor")
                .SingleAsync(ct)
                .WaitAsync(ct);
            var waitlist = await db.Waitlist.AsNoTracking()
                .Where(entry => entry.DoctorId == slot.DoctorId)
                .ToListAsync(ct)
                .WaitAsync(ct);
            var patientIds = waitlist.Select(entry => entry.PatientId).ToList();
            var patients = await db.Patients.AsNoTracking()
                .Where(patient => patientIds.Contains(patient.Id))
                .ToDictionaryAsync(patient => patient.Id, ct)
                .WaitAsync(ct);

            foreach (var entry in waitlist)
            {
                if (!patients.TryGetValue(entry.PatientId, out var patient))
                    continue;
                var notification = new WaitlistNotification(
                    patient.Id, patient.Email, patient.Name, doctorName, slot.StartsAtUtc);
                db.OutboxMessages.Add(new OutboxMessage(
                    ClinicId.New(),
                    "waitlist.slot_opened",
                    JsonSerializer.Serialize(notification, JsonOptions),
                    now,
                    traceParent));
            }

            AuditTrail.Add(
                db, request, user, now, "booking.cancelled", "Booking", booking.Id, booking.PatientId,
                new { booking.SlotId });

            if (PaymentCancellationPolicy.Covers(booking.SlotStartsAtUtc, now))
            {
                var payments = await db.Payments.AsNoTracking()
                    .Where(payment => payment.BookingId == id)
                    .ToListAsync(ct)
                    .WaitAsync(ct);
                foreach (var payment in payments)
                {
                    if (!PaymentCancellationPolicy.RequiresProviderAction(payment))
                        continue;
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
                }
            }

            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            request.HttpContext.Response.Headers["X-Slot-Version"] =
                (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);
            return Results.NoContent();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(409, "booking_conflict", "The booking could not be cancelled. Retry the request.");
        }
    }

    private static async Task<IResult> StartBookingArchiveAsync(
        BookingArchive archive,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var jobs = await archive
            .EnqueueDueAsync(clinicTime.UtcNow, ct)
            .WaitAsync(ct);
        return Results.Json(
            new BookingArchiveStartResponse(jobs.Select(ToArchiveJobResponse).ToList()),
            JsonOptions,
            statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> ListBookingArchiveJobsAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.BookingArchiveJobs.AsNoTracking();
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var jobs = await query
            .OrderByDescending(job => job.RequestedAtUtc).ThenBy(job => job.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var items = jobs.Select(ToArchiveJobResponse).ToList();
        return Results.Json(new PagedResponse<BookingArchiveJobResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> GetBookingArchiveJobAsync(
        Guid id, ClinicDbContext db, CancellationToken ct)
    {
        var job = await db.BookingArchiveJobs.AsNoTracking()
            .SingleOrDefaultAsync(job => job.Id == id, ct)
            .WaitAsync(ct);
        return job is null
            ? Problem(404, "archive_job_not_found", "No archive job with that id.")
            : Results.Json(ToArchiveJobResponse(job), JsonOptions);
    }

    private static BookingArchiveJobResponse ToArchiveJobResponse(BookingArchiveJob job) =>
        new(
            job.Id,
            job.MonthStartUtc,
            job.Status,
            job.TotalRows,
            job.MovedRows,
            job.RequestedAtUtc,
            job.StartedAtUtc,
            job.CompletedAtUtc,
            job.Error);

    private static IResult Replay(IdempotencyRecord record, string hash) =>
        record.RequestHash == hash
            ? Results.Text(record.Body, "application/json", statusCode: record.StatusCode)
            : Problem(409, "idempotency_conflict", "This key was used for a different request.");

    private static IResult Deny(HttpRequest request, BookingDenial denial)
    {
        if (denial.RetryAfterSeconds > 0)
        {
            request.HttpContext.Response.Headers.RetryAfter =
                denial.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        }
        return Problem(denial.StatusCode, denial.Code, denial.Detail);
    }

    private static string RequestHash(BookingRequest body)
    {
        var bytes = Encoding.UTF8.GetBytes($"{body.SlotId:N}:{body.PatientId:N}");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
