using System.Data;
using System.Security.Claims;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using ClinicApi.Slots;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Waitlist;

internal static class WaitlistEndpoints
{
    public static RouteGroupBuilder MapWaitlistEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/waitlist", ListWaitlistAsync)
            .Produces<PagedResponse<WaitlistResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization();
        v1.MapPost("/waitlist", JoinWaitlistAsync)
            .Accepts<WaitlistRequest>("application/json")
            .Produces<WaitlistResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(ClinicAuth.PatientSelfPolicy);
        v1.MapGet("/outbox/dead-letters", ListDeadLettersAsync)
            .Produces<PagedResponse<DeadLetterResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapPost("/outbox/dead-letters/{id:guid}/replay", ReplayDeadLetterAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        return v1;
    }

    private static async Task<IResult> ListWaitlistAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.Waitlist.AsNoTracking();
        if (!CanAccessClinicOperations(user))
        {
            if (PatientId(user) is not { } patientId)
                return Problem(403, "forbidden", "Only the patient or staff can list waitlist entries.");
            query = query.Where(entry => entry.PatientId == patientId);
        }

        var total = await query.CountAsync(ct).WaitAsync(ct);
        var rows = await query
            .OrderByDescending(entry => entry.CreatedAtUtc).ThenBy(entry => entry.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(entry => new WaitlistResponse(
                entry.Id, entry.PatientId, entry.DoctorId, entry.CreatedAtUtc, "", "", 0))
            .ToListAsync(ct)
            .WaitAsync(ct);
        var patientIds = rows.Select(row => row.PatientId).Distinct().ToList();
        var patientNames = await db.Patients.AsNoTracking()
            .Where(patient => patientIds.Contains(patient.Id))
            .Select(patient => new { patient.Id, patient.Name })
            .ToDictionaryAsync(patient => patient.Id, patient => patient.Name, ct)
            .WaitAsync(ct);
        var doctorIds = rows.Select(row => row.DoctorId).Distinct().ToList();
        var doctorNames = await db.Doctors.AsNoTracking()
            .Where(doctor => doctorIds.Contains(doctor.Id))
            .Select(doctor => new { doctor.Id, doctor.FullName })
            .ToDictionaryAsync(doctor => doctor.Id, doctor => doctor.FullName, ct)
            .WaitAsync(ct);
        var queue = await db.Waitlist.AsNoTracking()
            .Where(entry => doctorIds.Contains(entry.DoctorId))
            .OrderBy(entry => entry.CreatedAtUtc).ThenBy(entry => entry.Id)
            .Select(entry => new { entry.Id, entry.DoctorId })
            .ToListAsync(ct)
            .WaitAsync(ct);
        var positions = queue
            .GroupBy(entry => entry.DoctorId)
            .SelectMany(group => group.Select((entry, index) => new { entry.Id, Position = index + 1 }))
            .ToDictionary(entry => entry.Id, entry => entry.Position);
        var items = rows.Select(row => row with
        {
            PatientName = patientNames.GetValueOrDefault(row.PatientId, "Patient"),
            DoctorName = doctorNames.GetValueOrDefault(row.DoctorId, "Clinic doctor"),
            Position = positions.GetValueOrDefault(row.Id, 1),
        }).ToList();
        return Results.Json(new PagedResponse<WaitlistResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> JoinWaitlistAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        WaitlistRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<WaitlistRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.PatientId == Guid.Empty || parsed.DoctorId == Guid.Empty)
            return Problem(400, "invalid_body", "Body must contain patientId and doctorId.");
        if (parsed.PatientId != PatientId(user))
            return Problem(403, "forbidden", "Waitlist entries can only be created for the authenticated patient.");
        if (!await db.Patients.AnyAsync(
                patient => patient.Id == parsed.PatientId && patient.ErasedAtUtc == null, ct).WaitAsync(ct))
            return Problem(404, "patient_not_found", "No patient with that id.");
        if (!await db.Doctors.AnyAsync(doctor => doctor.Id == parsed.DoctorId, ct).WaitAsync(ct))
            return Problem(404, "doctor_not_found", "No doctor with that id.");

        var body = parsed;
        var now = clinicTime.UtcNow;
        var lockKey = $"waitlist:{body.PatientId:N}:{body.DoctorId:N}";
        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            await db.Database
                .ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct)
                .WaitAsync(ct);
            if (await db.Waitlist.AnyAsync(
                    entry => entry.PatientId == body.PatientId && entry.DoctorId == body.DoctorId, ct)
                    .WaitAsync(ct))
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(409, "already_on_waitlist", "This patient is already on that doctor's waitlist.");
            }

            var entry = new WaitlistEntry(ClinicId.New(), body.PatientId, body.DoctorId, now);
            var position = await db.Waitlist.CountAsync(existing => existing.DoctorId == body.DoctorId, ct)
                .WaitAsync(ct) + 1;
            db.Waitlist.Add(entry);
            AuditTrail.Add(
                db, request, user, now, "waitlist.joined", "WaitlistEntry", entry.Id, entry.PatientId,
                new { entry.DoctorId });
            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            var patientName = await db.Patients.AsNoTracking()
                .Where(patient => patient.Id == body.PatientId)
                .Select(patient => patient.Name)
                .SingleAsync(ct)
                .WaitAsync(ct);
            var doctorName = await db.Doctors.AsNoTracking()
                .Where(doctor => doctor.Id == body.DoctorId)
                .Select(doctor => doctor.FullName)
                .SingleAsync(ct)
                .WaitAsync(ct);
            return Results.Json(
                new WaitlistResponse(
                    entry.Id, entry.PatientId, entry.DoctorId, entry.CreatedAtUtc,
                    patientName, doctorName, position),
                JsonOptions,
                statusCode: 201);
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private static async Task<IResult> ListDeadLettersAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.OutboxDeadLetters.AsNoTracking();
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var items = await query
            .OrderByDescending(letter => letter.FailedAtUtc).ThenBy(letter => letter.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(letter => new DeadLetterResponse(
                letter.Id,
                letter.Type,
                letter.Attempts,
                letter.FailedAtUtc,
                letter.LastError))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return Results.Json(new PagedResponse<DeadLetterResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> ReplayDeadLetterAsync(
        Guid id, WaitlistOutbox outbox, CancellationToken ct) =>
        await outbox.ReplayAsync(id, ct)
            ? Results.NoContent()
            : Problem(404, "dead_letter_not_found", "No dead letter with that id.");
}
