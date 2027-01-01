using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClinicApi.Api;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using ClinicApi.Slots;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Assistant;

internal static class AssistantEndpoints
{
    public static RouteGroupBuilder MapAssistantEndpoints(this RouteGroupBuilder v1)
    {
        // an LLM round trip cannot fit the 3s database deadline, so this endpoint gets its own
        v1.MapPost("/assistant/messages", AskAssistantAsync)
            .Accepts<AssistantRequest>("application/json")
            .Produces<AssistantResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization()
            .WithRequestTimeout(TimeSpan.FromSeconds(30));
        return v1;
    }

    private static readonly Regex ClinicInfoFallbackPattern = new(
        @"services?|consult|follow-up|hours?|opening|location|parking|bring|cancel|reschedul|appointment dates?|doctors?|waitlist",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MyAppointmentsFallbackPattern = new(
        @"\bmy\b.{0,20}\b(appointments?|bookings?)\b|\b(appointments?|bookings?)\b.{0,20}\b(mine|my)\b|\b(upcoming|scheduled)\b.{0,20}\b(appointments?|bookings?)\b|\bdo i have\b.{0,20}\b(appointments?|bookings?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MyWaitlistFallbackPattern = new(
        @"\bmy\b.{0,20}\bwaitlist\b|\bwaitlist\b.{0,20}\b(my|me|position|status)\b|\bam i\b.{0,30}\bwaitlist\b|\bwhere am i\b.{0,30}\bwaitlist\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MyPaymentsFallbackPattern = new(
        @"\bmy\b.{0,20}\b(payments?|bills?|invoices?|refunds?|balance)\b|\b(payments?|bills?|invoices?)\b.{0,20}\b(mine|my)\b|\bhave i paid\b|\bdo i owe\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DoctorFallbackPattern = new(
        @"\b(who is|who's|who are|tell me about|profile|details?|info|biography|specialt(y|ies)|credentials?)\b.{0,40}\b(dr\.?|doctor|doctors|physician)\b|\b(dr\.?|doctor)\b.{0,30}\b(profile|details?|info|biography|specialt(y|ies)|credentials?)\b|\b(which|list)\b.{0,20}\b(doctors?|physicians?)\b|\bdr\.?\s+[a-z]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static async Task<IResult> AskAssistantAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        FeatureFlags flags,
        GroqAssistant assistant,
        AssistantBudget budget,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        AssistantRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<AssistantRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (string.IsNullOrWhiteSpace(parsed?.Message) || parsed.Message.Length > assistant.MaxInputChars)
            return Problem(400, "invalid_message", $"Body must contain a message of at most {assistant.MaxInputChars} characters.");
        if (AssistantGuardrails.IsPromptInjection(parsed.Message))
            return Problem(400, "message_rejected", AssistantGuardrails.InjectionRefusal);
        if (!assistant.IsConfigured)
        {
            return await FallbackOrUnavailableAsync(
                parsed.Message, user, db, flags, clinicTime, ct,
                () => Problem(503, "assistant_unconfigured", "The assistant is not configured on this service."));
        }

        var caller = TrafficCaller.Key(request);
        if (await budget.IsExhaustedAsync(caller, ct))
        {
            request.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(budget.TimeUntilReset().TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Problem(429, "assistant_budget_exhausted", "The assistant's daily token budget for this caller is used up.");
        }

        var patientId = PatientId(user);
        string reply;
        try
        {
            reply = await assistant.AskAsync(
                parsed.Message,
                (name, arguments) => name switch
                {
                    "search_slots" => SearchSlotsToolAsync(arguments, db, flags, clinicTime, ct),
                    "list_doctors" => ListDoctorsToolAsync(db, ct),
                    "list_services" => ListServicesToolAsync(db, ct),
                    "get_my_appointments" => GetMyAppointmentsToolAsync(patientId, db, clinicTime, ct),
                    "get_my_waitlist" => GetMyWaitlistToolAsync(patientId, db, clinicTime, ct),
                    "get_my_payments" => GetMyPaymentsToolAsync(patientId, db, clinicTime, ct),
                    _ => SearchClinicInfoToolAsync(arguments, db, ct),
                },
                ct,
                (tokens, usageCt) => budget.RecordAsync(caller, tokens, usageCt));
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            return await FallbackOrUnavailableAsync(
                parsed.Message, user, db, flags, clinicTime, ct,
                () => Problem(503, "assistant_unavailable", "The assistant could not be reached. Try again shortly."));
        }

        return Results.Json(new AssistantResponse(reply), JsonOptions);
    }

    private static async Task<IResult> FallbackOrUnavailableAsync(
        string message,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        FeatureFlags flags,
        ClinicTime clinicTime,
        CancellationToken ct,
        Func<IResult> unavailable)
    {
        var patientId = PatientId(user);
        if (MyAppointmentsFallbackPattern.IsMatch(message))
        {
            if (patientId is null)
                return unavailable();
            var json = await GetMyAppointmentsToolAsync(patientId, db, clinicTime, ct);
            return Results.Json(
                new AssistantResponse(AppointmentFallbackReply(json, clinicTime), Fallback: true), JsonOptions);
        }
        if (MyWaitlistFallbackPattern.IsMatch(message))
        {
            if (patientId is null)
                return unavailable();
            var json = await GetMyWaitlistToolAsync(patientId, db, clinicTime, ct);
            return Results.Json(
                new AssistantResponse(WaitlistFallbackReply(json), Fallback: true), JsonOptions);
        }
        if (MyPaymentsFallbackPattern.IsMatch(message))
        {
            if (patientId is null)
                return unavailable();
            var json = await GetMyPaymentsToolAsync(patientId, db, clinicTime, ct);
            return Results.Json(
                new AssistantResponse(PaymentsFallbackReply(json), Fallback: true), JsonOptions);
        }
        if (DoctorFallbackPattern.IsMatch(message))
        {
            var doctorReply = await DoctorFallbackReplyAsync(message, db, ct);
            if (doctorReply is not null)
                return Results.Json(new AssistantResponse(doctorReply, Fallback: true), JsonOptions);
        }

        var match = Regex.Match(message, @"\b\d{4}-\d{2}-\d{2}\b");
        if (!match.Success || !TryParseDate(match.Value, out var date))
        {
            if (!ClinicInfoFallbackPattern.IsMatch(message))
                return unavailable();
            var info = await SearchClinicInfoToolAsync(
                JsonSerializer.Serialize(new { query = message }), db, ct);
            var contents = new List<string>();
            using (var document = JsonDocument.Parse(info))
            {
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("content", out var content) && content.GetString() is { Length: > 0 } text)
                        contents.Add(text);
                }
            }
            if (contents.Count > 0)
                return Results.Json(new AssistantResponse(string.Join(" ", contents), Fallback: true), JsonOptions);
            return unavailable();
        }

        var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var slotsJson = await SearchSlotsToolAsync($"{{\"date\":\"{dateText}\"}}", db, flags, clinicTime, ct);
        var slots = JsonSerializer.Deserialize<List<SlotResponse>>(slotsJson, JsonOptions) ?? [];
        var zone = ZoneLabel(clinicTime);
        var reply = slots.Count == 0
            ? $"The assistant is unavailable. No slots are available on {dateText}."
            : $"The assistant is unavailable. Available slots on {dateText}: "
                + string.Join(", ", slots.Select(slot =>
                    clinicTime.ToLocalTime(slot.StartsAtUtc).ToString("HH:mm", CultureInfo.InvariantCulture) + " " + zone));
        return Results.Json(new AssistantResponse(reply, Fallback: true), JsonOptions);
    }

    private static string ZoneLabel(ClinicTime clinicTime) =>
        clinicTime.TimeZone.Id == "Asia/Manila" ? "PHT" : clinicTime.TimeZone.StandardName;

    private static string FormatLocal(ClinicTime clinicTime, DateTime utc) =>
        clinicTime.ToLocalTime(utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        + " " + ZoneLabel(clinicTime);

    private static async Task<string?> DoctorFallbackReplyAsync(
        string message, ClinicReadDbContext db, CancellationToken ct)
    {
        var doctorsJson = await ListDoctorsToolAsync(db, ct);
        using var document = JsonDocument.Parse(doctorsJson);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return null;
        var doctors = document.RootElement.EnumerateArray()
            .Select(item => new
            {
                FullName = item.GetProperty("fullName").GetString(),
                Specialty = item.TryGetProperty("specialty", out var specialty) ? specialty.GetString() : null,
                Bio = item.TryGetProperty("bio", out var bio) ? bio.GetString() : null,
            })
            .Where(doctor => !string.IsNullOrWhiteSpace(doctor.FullName))
            .ToList();
        if (doctors.Count == 0)
            return null;
        var normalizedMessage = NormalizeName(message);
        var matched = doctors.FirstOrDefault(doctor =>
            normalizedMessage.Contains(NormalizeName(doctor.FullName!)));
        if (matched is not null)
        {
            var role = string.IsNullOrWhiteSpace(matched.Specialty)
                ? "a doctor at our clinic"
                : $"a {matched.Specialty} doctor at our clinic";
            var bio = string.IsNullOrWhiteSpace(matched.Bio) ? "" : " " + matched.Bio;
            return $"{matched.FullName} is {role}.{bio} I can check their available slots if you share a date.";
        }
        var names = string.Join(", ", doctors.Select(doctor => doctor.FullName));
        if (Regex.IsMatch(message, @"\b(which|list|who are)\b.{0,20}\b(doctors?|physicians?)\b", RegexOptions.IgnoreCase))
            return "Our clinic doctors are: " + names + ".";
        return "I couldn't find that doctor in our clinic list. Our clinic doctors are: " + names + ".";
    }

    private static string NormalizeName(string value) =>
        Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

    private static string AppointmentFallbackReply(string json, ClinicTime clinicTime)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return "I could not check your appointments right now.";
        var items = document.RootElement.EnumerateArray().ToList();
        if (items.Count == 0)
            return "You have no appointments.";
        var parts = items.Select(item =>
        {
            var doctorName = item.GetProperty("doctorName").GetString();
            if (item.TryGetProperty("startsAtLocal", out var local) && local.GetString() is { Length: > 0 } localText)
                return $"{localText} with {doctorName}";
            return DateTime.TryParse(
                item.GetProperty("startsAtUtc").GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var starts)
                ? $"{FormatLocal(clinicTime, starts)} with {doctorName}"
                : $"with {doctorName}";
        });
        return "Your appointments: " + string.Join("; ", parts) + ".";
    }

    private static string WaitlistFallbackReply(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return "I could not check your waitlist entries right now.";
        var items = document.RootElement.EnumerateArray().ToList();
        if (items.Count == 0)
            return "You are not on any waitlist.";
        var parts = items.Select(item =>
            $"{item.GetProperty("doctorName").GetString()} (position {item.GetProperty("position").GetInt32()})");
        return "You are on the waitlist for: " + string.Join("; ", parts) + ".";
    }

    private static string PaymentsFallbackReply(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return "I could not check your payments right now.";
        var items = document.RootElement.EnumerateArray().ToList();
        if (items.Count == 0)
            return "You have no payments.";
        var parts = items.Select(item =>
        {
            var amount = item.GetProperty("amountCentavos").GetInt64() / 100m;
            var currency = item.GetProperty("currency").GetString();
            var status = item.GetProperty("status").GetString();
            return $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {currency} {status}";
        });
        return "Your payments: " + string.Join("; ", parts) + ".";
    }

    private static async Task<string> SearchClinicInfoToolAsync(
        string arguments, ClinicReadDbContext db, CancellationToken ct)
    {
        string? query = null;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.TryGetProperty("query", out var queryElement))
                query = queryElement.GetString();
        }
        catch (JsonException)
        {
            return "{\"error\":\"invalid_arguments\"}";
        }

        if (string.IsNullOrWhiteSpace(query))
            return "{\"error\":\"query is required\"}";
        if (query.Length > 500)
            query = query[..500];

        var embedding = TextEmbedder.Embed(query);
        var matches = await db.ClinicDocuments.AsNoTracking()
            .Select(document => new
            {
                document.Title,
                document.Content,
                Distance = document.Embedding.CosineDistance(embedding),
            })
            .OrderBy(match => match.Distance)
            .Take(3)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var relevant = matches
            .Where(match => match.Distance <= 0.65)
            .Select(match => new { match.Title, match.Content })
            .ToList();
        return JsonSerializer.Serialize(relevant, JsonOptions);
    }

    private static async Task<string> SearchSlotsToolAsync(
        string arguments,
        ClinicReadDbContext db,
        FeatureFlags flags,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        string? dateText = null;
        string? endDateText = null;
        string? doctorText = null;
        string? doctorName = null;
        var days = 1;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.TryGetProperty("date", out var dateElement))
                dateText = dateElement.GetString();
            if (document.RootElement.TryGetProperty("endDate", out var endDateElement))
                endDateText = endDateElement.GetString();
            if (document.RootElement.TryGetProperty("doctorId", out var doctorElement))
                doctorText = doctorElement.GetString();
            if (document.RootElement.TryGetProperty("doctorName", out var doctorNameElement))
                doctorName = doctorNameElement.GetString();
            if (document.RootElement.TryGetProperty("days", out var daysElement))
            {
                if (!daysElement.TryGetInt32(out days) || days < 1 || days > 14)
                    return "{\"error\":\"days must be between 1 and 14\"}";
            }
        }
        catch (JsonException)
        {
            return "{\"error\":\"invalid_arguments\"}";
        }

        DateOnly date;
        if (string.IsNullOrWhiteSpace(dateText))
        {
            date = clinicTime.LocalDate(clinicTime.UtcNow);
        }
        else if (!TryParseDate(dateText, out date))
        {
            return "{\"error\":\"date must be yyyy-MM-dd\"}";
        }
        if (!string.IsNullOrWhiteSpace(endDateText))
        {
            if (!TryParseDate(endDateText, out var endDate))
                return "{\"error\":\"endDate must be yyyy-MM-dd\"}";
            var rangeDays = endDate.DayNumber - date.DayNumber + 1;
            if (rangeDays < 1 || rangeDays > 14)
                return "{\"error\":\"date range must be between 1 and 14 days\"}";
            days = rangeDays;
        }
        if (!TryParseOptionalGuid(doctorText ?? "", out var doctorId))
            return "{\"error\":\"doctorId must be a GUID\"}";

        var (startUtc, _) = clinicTime.DayRangeUtc(date);
        var (endUtc, _) = clinicTime.DayRangeUtc(date.AddDays(days));
        DateTime? cutoffUtc = null;
        if (flags.IsOn("SameDayCutoff", doctorId?.ToString() ?? "all"))
        {
            var hours = flags.GetInt("SameDayCutoff", "Hours", 2);
            cutoffUtc = clinicTime.UtcNow.AddHours(hours);
        }

        var query = from slot in db.Slots.AsNoTracking()
                    join doctor in db.Doctors.AsNoTracking() on slot.DoctorId equals doctor.Id
                    where !slot.IsBooked && slot.StartsAtUtc >= startUtc && slot.StartsAtUtc < endUtc
                    select new { slot, doctorName = doctor.FullName };
        if (doctorId is not null)
            query = query.Where(row => row.slot.DoctorId == doctorId);
        if (!string.IsNullOrWhiteSpace(doctorName))
        {
            var name = doctorName.Trim().ToLowerInvariant();
            var matchingDoctorIds = await db.Doctors.AsNoTracking()
                .Where(doctor => doctor.FullName.ToLower().Contains(name))
                .Select(doctor => doctor.Id)
                .ToListAsync(ct)
                .WaitAsync(ct);
            if (matchingDoctorIds.Count == 0)
                return "{\"error\":\"doctor_not_found\"}";
            query = query.Where(row => matchingDoctorIds.Contains(row.slot.DoctorId));
        }
        if (cutoffUtc is not null)
            query = query.Where(row => row.slot.StartsAtUtc >= cutoffUtc.Value);

        var rows = await query
            .OrderBy(row => row.slot.StartsAtUtc)
            .Take(40)
            .Select(row => new
            {
                id = row.slot.Id,
                doctorId = row.slot.DoctorId,
                doctorName = row.doctorName,
                startsAtUtc = row.slot.StartsAtUtc,
            })
            .ToListAsync(ct)
            .WaitAsync(ct);
        var items = rows.Select(row => new
        {
            row.id,
            row.doctorId,
            row.doctorName,
            startsAtUtc = row.startsAtUtc,
            startsAtLocal = FormatLocal(clinicTime, row.startsAtUtc),
            timeZone = ZoneLabel(clinicTime),
        });
        return JsonSerializer.Serialize(items, JsonOptions);
    }

    private static async Task<string> GetMyAppointmentsToolAsync(
        Guid? patientId,
        ClinicReadDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (patientId is not { } id)
            return "{\"error\":\"patient_required\"}";
        var now = clinicTime.UtcNow;
        var rows = await (
                from booking in db.Bookings.AsNoTracking()
                join slot in db.Slots.AsNoTracking() on booking.SlotId equals slot.Id
                join doctor in db.Doctors.AsNoTracking() on slot.DoctorId equals doctor.Id
                where booking.PatientId == id
                orderby booking.SlotStartsAtUtc < now,
                    booking.SlotStartsAtUtc >= now ? booking.SlotStartsAtUtc : DateTime.MaxValue,
                    booking.SlotStartsAtUtc descending,
                    booking.Id
                select new
                {
                    id = booking.Id,
                    slotId = booking.SlotId,
                    doctorId = doctor.Id,
                    doctorName = doctor.FullName,
                    startsAtUtc = booking.SlotStartsAtUtc,
                    createdAtUtc = booking.CreatedAtUtc,
                })
            .Take(20)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var items = rows.Select(row => new
        {
            row.id,
            row.slotId,
            row.doctorId,
            row.doctorName,
            row.startsAtUtc,
            startsAtLocal = FormatLocal(clinicTime, row.startsAtUtc),
            row.createdAtUtc,
            createdAtLocal = FormatLocal(clinicTime, row.createdAtUtc),
            timeZone = ZoneLabel(clinicTime),
        });
        return JsonSerializer.Serialize(items, JsonOptions);
    }

    private static async Task<string> GetMyWaitlistToolAsync(
        Guid? patientId,
        ClinicReadDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (patientId is not { } id)
            return "{\"error\":\"patient_required\"}";
        var rows = await (
                from entry in db.Waitlist.AsNoTracking()
                join doctor in db.Doctors.AsNoTracking() on entry.DoctorId equals doctor.Id
                where entry.PatientId == id
                orderby entry.CreatedAtUtc descending, entry.Id
                select new
                {
                    id = entry.Id,
                    doctorId = entry.DoctorId,
                    doctorName = doctor.FullName,
                    createdAtUtc = entry.CreatedAtUtc,
                    position = db.Waitlist.Count(other =>
                        other.DoctorId == entry.DoctorId && other.CreatedAtUtc < entry.CreatedAtUtc) + 1,
                })
            .Take(20)
            .ToListAsync(ct)
            .WaitAsync(ct);
        var items = rows.Select(row => new
        {
            row.id,
            row.doctorId,
            row.doctorName,
            row.createdAtUtc,
            createdAtLocal = FormatLocal(clinicTime, row.createdAtUtc),
            row.position,
            timeZone = ZoneLabel(clinicTime),
        });
        return JsonSerializer.Serialize(items, JsonOptions);
    }

    private static async Task<string> GetMyPaymentsToolAsync(
        Guid? patientId,
        ClinicReadDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (patientId is not { } id)
            return "{\"error\":\"patient_required\"}";
        var rows = await db.Payments.AsNoTracking()
            .Where(payment => payment.PatientId == id)
            .OrderByDescending(payment => payment.CreatedAtUtc).ThenBy(payment => payment.Id)
            .Take(20)
            .Select(payment => new
            {
                id = payment.Id,
                bookingId = payment.BookingId,
                status = payment.Status,
                amountCentavos = payment.AmountCentavos,
                currency = payment.Currency,
                refundedCentavos = payment.RefundedCentavos,
                createdAtUtc = payment.CreatedAtUtc,
                paidAtUtc = payment.PaidAtUtc,
            })
            .ToListAsync(ct)
            .WaitAsync(ct);
        var items = rows.Select(row => new
        {
            row.id,
            row.bookingId,
            row.status,
            row.amountCentavos,
            row.currency,
            row.refundedCentavos,
            row.createdAtUtc,
            createdAtLocal = FormatLocal(clinicTime, row.createdAtUtc),
            row.paidAtUtc,
            paidAtLocal = row.paidAtUtc is { } paid ? FormatLocal(clinicTime, paid) : null,
            timeZone = ZoneLabel(clinicTime),
        });
        return JsonSerializer.Serialize(items, JsonOptions);
    }

    private static async Task<string> ListDoctorsToolAsync(ClinicReadDbContext db, CancellationToken ct)
    {
        var doctors = await db.Doctors.AsNoTracking()
            .OrderBy(doctor => doctor.FullName).ThenBy(doctor => doctor.Id)
            .Select(doctor => new
            {
                id = doctor.Id,
                fullName = doctor.FullName,
                specialty = doctor.Specialty,
                bio = doctor.Bio,
                photoUrl = doctor.PhotoUrl,
            })
            .ToListAsync(ct)
            .WaitAsync(ct);
        return JsonSerializer.Serialize(doctors, JsonOptions);
    }

    private static async Task<string> ListServicesToolAsync(ClinicReadDbContext db, CancellationToken ct)
    {
        var services = await db.Services.AsNoTracking()
            .OrderBy(service => service.Name).ThenBy(service => service.Id)
            .Select(service => new { id = service.Id, name = service.Name, durationMinutes = service.DurationMinutes })
            .ToListAsync(ct)
            .WaitAsync(ct);
        return JsonSerializer.Serialize(services, JsonOptions);
    }
}
