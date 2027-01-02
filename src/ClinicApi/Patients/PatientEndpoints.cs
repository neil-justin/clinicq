using System.Security.Claims;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Patients;

internal static class PatientEndpoints
{
    public static RouteGroupBuilder MapPatientEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/patients/me", GetPatientProfileAsync)
            .Produces<PatientResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.PatientSelfPolicy);
        v1.MapGet("/patients/me/export", ExportPatientDataAsync)
            .Produces(StatusCodes.Status200OK, null, "application/x-ndjson")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.PatientSelfPolicy)
            .WithRequestTimeout(TimeSpan.FromSeconds(30));
        v1.MapDelete("/patients/me", ErasePatientDataAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.PatientSelfPolicy);
        return v1;
    }

    private static async Task<IResult> GetPatientProfileAsync(
        ClaimsPrincipal user,
        ClinicReadDbContext readDb,
        CancellationToken ct)
    {
        if (PatientId(user) is not { } patientId)
            return Problem(403, "forbidden", "Only the patient can read their own profile.");
        var patient = await readDb.Patients.AsNoTracking()
            .Where(candidate => candidate.Id == patientId && candidate.ErasedAtUtc == null)
            .Select(candidate => new PatientResponse(candidate.Id, candidate.Name, candidate.Email))
            .SingleOrDefaultAsync(ct)
            .WaitAsync(ct);
        return patient is null
            ? Problem(404, "patient_not_found", "No patient with that id.")
            : Results.Json(patient, JsonOptions);
    }

    private static async Task<IResult> ExportPatientDataAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext writeDb,
        PatientDataLifecycle lifecycle,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (PatientId(user) is not { } patientId)
            return Problem(403, "forbidden", "Only the patient can export their own data.");
        var patient = await lifecycle.FindExportableAsync(patientId, ct);
        if (patient is null)
            return Problem(404, "patient_not_found", "No patient with that id.");

        AuditTrail.Add(
            writeDb, request, user, clinicTime.UtcNow, "patient.exported", "Patient", patientId, patientId);
        await writeDb.SaveChangesAsync(ct).WaitAsync(ct);

        return Results.Stream(
            async stream => await lifecycle.StreamExportAsync(patient, stream, ct),
            "application/x-ndjson");
    }

    private static async Task<IResult> ErasePatientDataAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        PatientDataLifecycle lifecycle,
        CancellationToken ct)
    {
        if (PatientId(user) is not { } patientId)
            return Problem(403, "forbidden", "Only the patient can erase their own data.");
        return await lifecycle.EraseAsync(patientId, request, user, ct)
            ? Results.NoContent()
            : Problem(404, "patient_not_found", "No patient with that id.");
    }
}
