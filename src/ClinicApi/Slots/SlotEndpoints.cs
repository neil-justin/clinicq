using ClinicApi.Security;
using System.Text.Json;
using System.Globalization;
using System.Text;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Slots;

internal static class SlotEndpoints
{
    public static RouteGroupBuilder MapSlotEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/slots", GetSlotsAsync)
            .Produces<PagedResponse<SlotResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        v1.MapGet("/staff/slots", ListStaffSlotsAsync)
            .Produces<PagedResponse<SlotListItemResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapPost("/slots", CreateSlotAsync)
            .Accepts<SlotRequest>("application/json")
            .Produces<SlotResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapDelete("/slots/{id:guid}", DeleteSlotAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        return v1;
    }

    private static async Task<IResult> DeleteSlotAsync(
        Guid id,
        HttpRequest request,
        ClinicDbContext db,
        SlotSearchCache cache,
        CancellationToken ct)
    {
        var deleted = await db.Slots
            .Where(slot => slot.Id == id && !slot.IsBooked)
            .ExecuteDeleteAsync(ct)
            .WaitAsync(ct);
        if (deleted == 0)
        {
            var exists = await db.Slots.AsNoTracking().AnyAsync(slot => slot.Id == id, ct).WaitAsync(ct);
            return exists
                ? Problem(409, "slot_booked", "Booked slots cannot be removed.")
                : Problem(404, "slot_not_found", "No slot with that id.");
        }

        request.HttpContext.Response.Headers["X-Slot-Version"] =
            (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);
        return Results.NoContent();
    }

    private static async Task<IResult> ListStaffSlotsAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        ClinicTime clinicTime,
        string? date,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.Slots.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(date))
        {
            if (!TryParseDate(date, out var parsedDate))
                return Problem(400, "invalid_date", "Use a date in yyyy-MM-dd format.");
            var (startUtc, endUtc) = clinicTime.DayRangeUtc(parsedDate);
            query = query.Where(slot => slot.StartsAtUtc >= startUtc && slot.StartsAtUtc < endUtc);
        }
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var rows = await query
            .OrderBy(slot => slot.StartsAtUtc).ThenBy(slot => slot.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(slot => new SlotListItemResponse(
                slot.Id, slot.DoctorId, slot.StartsAtUtc, slot.IsBooked, "", null))
            .ToListAsync(ct)
            .WaitAsync(ct);
        var doctorIds = rows.Select(row => row.DoctorId).Distinct().ToList();
        var doctorNames = await db.Doctors.AsNoTracking()
            .Where(doctor => doctorIds.Contains(doctor.Id))
            .Select(doctor => new { doctor.Id, doctor.FullName })
            .ToDictionaryAsync(doctor => doctor.Id, doctor => doctor.FullName, ct)
            .WaitAsync(ct);
        var slotIds = rows.Where(row => row.IsBooked).Select(row => row.Id).ToList();
        var bookedPatients = await (
                from booking in db.Bookings.AsNoTracking()
                join patient in db.Patients.AsNoTracking() on booking.PatientId equals patient.Id
                where slotIds.Contains(booking.SlotId)
                select new { booking.SlotId, PatientName = patient.Name })
            .ToDictionaryAsync(item => item.SlotId, item => item.PatientName, ct)
            .WaitAsync(ct);
        var items = rows.Select(row => row with
        {
            DoctorName = doctorNames.GetValueOrDefault(row.DoctorId, "Clinic doctor"),
            PatientName = row.IsBooked ? bookedPatients.GetValueOrDefault(row.Id) : null,
        }).ToList();
        return Results.Json(new PagedResponse<SlotListItemResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> CreateSlotAsync(
        HttpRequest request, ClinicDbContext db, SlotSearchCache cache, CancellationToken ct)
    {
        SlotRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<SlotRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.DoctorId == Guid.Empty || parsed.StartsAtUtc == default)
            return Problem(400, "invalid_body", "Body must contain doctorId and startsAtUtc.");

        if (!await db.Doctors.AnyAsync(doctor => doctor.Id == parsed.DoctorId, ct).WaitAsync(ct))
            return Problem(404, "doctor_not_found", "No doctor with that id.");

        var startsAtUtc = parsed.StartsAtUtc.Kind switch
        {
            DateTimeKind.Utc => parsed.StartsAtUtc,
            DateTimeKind.Local => parsed.StartsAtUtc.ToUniversalTime(),
            _ => DateTime.SpecifyKind(parsed.StartsAtUtc, DateTimeKind.Utc),
        };
        var slot = new Slot(ClinicId.New(), parsed.DoctorId, startsAtUtc, false);
        db.Slots.Add(slot);
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        request.HttpContext.Response.Headers["X-Slot-Version"] =
            (await cache.InvalidateAsync()).ToString(CultureInfo.InvariantCulture);
        return Results.Json(
            new SlotResponse(slot.Id, slot.DoctorId, slot.StartsAtUtc),
            JsonOptions,
            statusCode: 201);
    }

    private static async Task<IResult> GetSlotsAsync(
        HttpRequest request,
        SlotSearchCache cache,
        FeatureFlags flags,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (!TryParseDate(request.Query["date"].ToString(), out var date))
            return Problem(400, "invalid_date", "Use a date in yyyy-MM-dd format.");
        if (!TryParseOptionalGuid(request.Query["doctorId"].ToString(), out var doctorId))
            return Problem(400, "invalid_doctor_id", "doctorId must be a GUID.");
        if (!TryParsePage(request.Query["page"].ToString(), 1, out var page) ||
            !TryParsePage(request.Query["pageSize"].ToString(), 20, out var pageSize) ||
            pageSize > 100)
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        if (!TryParseMinVersion(request.Query["minVersion"].ToString(), out var minVersion))
            return Problem(400, "invalid_min_version", "minVersion must be a non-negative integer.");

        DateTime? cutoffUtc = null;
        // the cohort is the doctor, so the rule can roll out one doctor at a time
        if (flags.IsOn("SameDayCutoff", doctorId?.ToString() ?? "all"))
        {
            var hours = flags.GetInt("SameDayCutoff", "Hours", 2);
            cutoffUtc = clinicTime.UtcNow.AddHours(hours);
        }

        var result = await cache.SearchAsync(
            new SlotSearchQuery(date, doctorId, page, pageSize, cutoffUtc), minVersion, ct);
        var response = request.HttpContext.Response;
        response.Headers.ETag = result.ETag;
        response.Headers["X-Slot-Version"] = result.Version.ToString(CultureInfo.InvariantCulture);
        response.Headers["X-Cache"] = result.CacheStatus;
        response.Headers.CacheControl = cache.CacheControl;
        response.Headers["CDN-Cache-Control"] = cache.EdgeCacheControl;
        response.Headers.Vary = "Accept-Encoding";
        if (IsNotModified(request.Headers.IfNoneMatch.ToString(), result.ETag))
            return Results.StatusCode(StatusCodes.Status304NotModified);

        return Results.Text(result.Body, "application/json", Encoding.UTF8);
    }
}
