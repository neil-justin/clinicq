using System.Globalization;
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

    private static async Task<IResult> AskAssistantAsync(
        HttpRequest request,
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
                parsed.Message, db, flags, clinicTime, ct,
                () => Problem(503, "assistant_unconfigured", "The assistant is not configured on this service."));
        }

        var caller = TrafficCaller.Key(request);
        if (await budget.IsExhaustedAsync(caller, ct))
        {
            request.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(budget.TimeUntilReset().TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Problem(429, "assistant_budget_exhausted", "The assistant's daily token budget for this caller is used up.");
        }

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
                    _ => SearchClinicInfoToolAsync(arguments, db, ct),
                },
                ct,
                (tokens, usageCt) => budget.RecordAsync(caller, tokens, usageCt));
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException)
        {
            return await FallbackOrUnavailableAsync(
                parsed.Message, db, flags, clinicTime, ct,
                () => Problem(503, "assistant_unavailable", "The assistant could not be reached. Try again shortly."));
        }

        return Results.Json(new AssistantResponse(reply), JsonOptions);
    }

    private static async Task<IResult> FallbackOrUnavailableAsync(
        string message,
        ClinicReadDbContext db,
        FeatureFlags flags,
        ClinicTime clinicTime,
        CancellationToken ct,
        Func<IResult> unavailable)
    {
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
        var json = await SearchSlotsToolAsync($"{{\"date\":\"{dateText}\"}}", db, flags, clinicTime, ct);
        var slots = JsonSerializer.Deserialize<List<SlotResponse>>(json, JsonOptions) ?? [];
        var reply = slots.Count == 0
            ? $"The assistant is unavailable. No slots are available on {dateText}."
            : $"The assistant is unavailable. Available slots on {dateText}: "
                + string.Join(", ", slots.Select(slot =>
                    slot.StartsAtUtc.ToString("HH:mm", CultureInfo.InvariantCulture) + " UTC"));
        return Results.Json(new AssistantResponse(reply, Fallback: true), JsonOptions);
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
        string? doctorText = null;
        var days = 1;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.TryGetProperty("date", out var dateElement))
                dateText = dateElement.GetString();
            if (document.RootElement.TryGetProperty("doctorId", out var doctorElement))
                doctorText = doctorElement.GetString();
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
        if (!TryParseOptionalGuid(doctorText ?? "", out var doctorId))
            return "{\"error\":\"doctorId must be a GUID\"}";

        var (startUtc, _) = clinicTime.DayRangeUtc(date);
        var (_, endUtc) = clinicTime.DayRangeUtc(date.AddDays(days));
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
        if (cutoffUtc is not null)
            query = query.Where(row => row.slot.StartsAtUtc >= cutoffUtc.Value);

        var items = await query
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
        return JsonSerializer.Serialize(items, JsonOptions);
    }

    private static async Task<string> ListDoctorsToolAsync(ClinicReadDbContext db, CancellationToken ct)
    {
        var doctors = await db.Doctors.AsNoTracking()
            .OrderBy(doctor => doctor.FullName).ThenBy(doctor => doctor.Id)
            .Select(doctor => new { id = doctor.Id, fullName = doctor.FullName })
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
