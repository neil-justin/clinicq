using System.Security.Claims;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Waitlist;

internal static class WaitlistEndpoints
{
    public static RouteGroupBuilder MapWaitlistEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/waitlist", JoinWaitlistAsync)
            .Accepts<WaitlistRequest>("application/json")
            .Produces<WaitlistResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.PatientPolicy);
        v1.MapPost("/outbox/dead-letters/{id:guid}/replay", ReplayDeadLetterAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.StaffPolicy);
        return v1;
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

        var now = clinicTime.UtcNow;
        var entry = new WaitlistEntry(ClinicId.New(), parsed.PatientId, parsed.DoctorId, now);
        db.Waitlist.Add(entry);
        AuditTrail.Add(
            db, request, user, now, "waitlist.joined", "WaitlistEntry", entry.Id, entry.PatientId,
            new { entry.DoctorId });
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        return Results.Json(
            new WaitlistResponse(entry.Id, entry.PatientId, entry.DoctorId, entry.CreatedAtUtc),
            JsonOptions,
            statusCode: 201);
    }

    private static async Task<IResult> ReplayDeadLetterAsync(
        Guid id, WaitlistOutbox outbox, CancellationToken ct) =>
        await outbox.ReplayAsync(id, ct)
            ? Results.NoContent()
            : Problem(404, "dead_letter_not_found", "No dead letter with that id.");
}
