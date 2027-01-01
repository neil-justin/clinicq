using ClinicApi.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Catalog;

internal static class CatalogEndpoints
{
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/doctors", GetDoctorsAsync)
            .Produces<IReadOnlyList<DoctorResponse>>();
        v1.MapGet("/services", GetServicesAsync)
            .Produces<IReadOnlyList<ServiceResponse>>();
        return v1;
    }

    private static async Task<IResult> GetDoctorsAsync(ClinicReadDbContext db, CancellationToken ct)
    {
        var doctors = await db.Doctors.AsNoTracking()
            .OrderBy(doctor => doctor.FullName).ThenBy(doctor => doctor.Id)
            .Select(doctor => new DoctorResponse(
                doctor.Id, doctor.FullName, doctor.Specialty, doctor.Bio, doctor.PhotoUrl))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return Results.Json(doctors, JsonOptions);
    }

    private static async Task<IResult> GetServicesAsync(ClinicReadDbContext db, CancellationToken ct)
    {
        var services = await db.Services.AsNoTracking()
            .OrderBy(service => service.Name).ThenBy(service => service.Id)
            .Select(service => new ServiceResponse(service.Id, service.Name, service.DurationMinutes))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return Results.Json(services, JsonOptions);
    }
}
