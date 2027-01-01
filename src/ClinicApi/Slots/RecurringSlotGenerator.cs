using System.Globalization;
using System.Security.Cryptography;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Slots;

public sealed record PlannedSlot(Guid Id, Guid DoctorId, DateTime StartsAtUtc);

/// <summary>Builds deterministic daily clinic slots for every doctor across a rolling local-date horizon.</summary>
public static class RecurringSlotSchedule
{
    public static readonly IReadOnlyList<TimeOnly> DefaultTimes =
    [
        new(9, 0),
        new(10, 0),
        new(11, 0),
        new(14, 0),
        new(15, 0),
    ];

    public static Guid SlotId(Guid doctorId, DateTime startsAtUtc)
    {
        Span<byte> input = stackalloc byte[24];
        doctorId.TryWriteBytes(input[..16]);
        BitConverter.TryWriteBytes(input[16..], startsAtUtc.Ticks);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(input, hash);
        var bytes = hash[..16].ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    public static IReadOnlyList<PlannedSlot> Plan(
        TimeZoneInfo timeZone,
        DateOnly localToday,
        DateTime nowUtc,
        IReadOnlyList<Guid> doctorIds,
        IReadOnlyList<TimeOnly> times,
        int daysAhead)
    {
        var planned = new List<PlannedSlot>();
        var horizon = Math.Max(1, daysAhead);
        for (var offset = 0; offset < horizon; offset++)
        {
            var day = localToday.AddDays(offset);
            foreach (var time in times)
            {
                var startsAtUtc = ToUtc(timeZone, day, time);
                if (startsAtUtc <= nowUtc)
                    continue;
                foreach (var doctorId in doctorIds)
                {
                    planned.Add(new PlannedSlot(
                        SlotId(doctorId, startsAtUtc), doctorId, startsAtUtc));
                }
            }
        }

        return planned;
    }

    public static DateTime ToUtc(TimeZoneInfo timeZone, DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        if (timeZone.IsAmbiguousTime(local))
            return DateTime.SpecifyKind(local - timeZone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeToUtc(local, timeZone);
    }
}

/// <summary>
/// Ensures every doctor has slots for the next 60 local days without duplicating existing
/// doctor-days. Runs at startup and daily from <see cref="RecurringSlotWorker"/>.
/// </summary>
public sealed class RecurringSlotGenerator(
    ClinicDbContext db,
    ClinicTime clinicTime,
    IConfiguration configuration,
    ILogger<RecurringSlotGenerator> logger)
{
    public const int DefaultDaysAhead = 60;

    public async Task<int> EnsureAsync(CancellationToken ct = default)
    {
        var daysAhead = Math.Clamp(
            configuration.GetValue("Slots:Recurring:DaysAhead", DefaultDaysAhead), 1, 365);
        var times = ReadTimes(configuration, logger);
        var now = clinicTime.UtcNow;
        var localToday = clinicTime.LocalDate(now);
        var zone = clinicTime.TimeZone;
        var startUtc = RecurringSlotSchedule.ToUtc(zone, localToday, TimeOnly.MinValue);
        var endUtc = RecurringSlotSchedule.ToUtc(zone, localToday.AddDays(daysAhead), TimeOnly.MinValue);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext('clinic_recurring_slots'))", ct);

        var doctorIds = await db.Doctors.AsNoTracking()
            .OrderBy(doctor => doctor.Id)
            .Select(doctor => doctor.Id)
            .ToListAsync(ct);
        if (doctorIds.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return 0;
        }

        var existing = await db.Slots.AsNoTracking()
            .Where(slot => slot.StartsAtUtc >= startUtc && slot.StartsAtUtc < endUtc)
            .Select(slot => new { slot.DoctorId, slot.StartsAtUtc })
            .ToListAsync(ct);
        var coveredDoctorDays = existing
            .Select(slot => (
                slot.DoctorId,
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(slot.StartsAtUtc, DateTimeKind.Utc), zone))))
            .ToHashSet();

        var inserted = 0;
        var missingDoctors = new List<Guid>();
        for (var offset = 0; offset < daysAhead; offset++)
        {
            var day = localToday.AddDays(offset);
            missingDoctors.Clear();
            missingDoctors.AddRange(doctorIds.Where(doctorId => !coveredDoctorDays.Contains((doctorId, day))));
            if (missingDoctors.Count == 0)
                continue;

            var planned = RecurringSlotSchedule.Plan(
                zone, day, now, missingDoctors, times, daysAhead: 1);
            inserted += await InsertAsync(planned, ct);
        }

        await transaction.CommitAsync(ct);
        if (inserted > 0)
            logger.LogInformation("Recurring slot generation added {SlotCount} slots.", inserted);
        return inserted;
    }

    private async Task<int> InsertAsync(IReadOnlyList<PlannedSlot> planned, CancellationToken ct)
    {
        const int batchSize = 400;
        var previousTimeout = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(30));
        var inserted = 0;
        try
        {
            foreach (var batch in planned.Chunk(batchSize))
            {
                var values = string.Join(",\n", batch.Select(slot =>
                    $"('{slot.Id}', '{slot.DoctorId}', '{slot.StartsAtUtc:yyyy-MM-ddTHH:mm:ssZ}', false)"));
                var sql = $"""
                    INSERT INTO "Slots" ("Id", "DoctorId", "StartsAtUtc", "IsBooked")
                    VALUES
                    {values}
                    ON CONFLICT ("Id") DO NOTHING;
                    """;
                inserted += await db.Database.ExecuteSqlRawAsync(sql, ct);
            }
        }
        finally
        {
            db.Database.SetCommandTimeout(previousTimeout);
        }
        return inserted;
    }

    private static IReadOnlyList<TimeOnly> ReadTimes(IConfiguration configuration, ILogger logger)
    {
        var configured = configuration["Slots:Recurring:Times"];
        if (string.IsNullOrWhiteSpace(configured))
            return RecurringSlotSchedule.DefaultTimes;
        var parsed = new List<TimeOnly>();
        foreach (var part in configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TimeOnly.TryParseExact(part, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                logger.LogWarning("Slots:Recurring:Times contains invalid time '{Value}'; using defaults.", part);
                return RecurringSlotSchedule.DefaultTimes;
            }
            parsed.Add(time);
        }
        return parsed.Count == 0
            ? RecurringSlotSchedule.DefaultTimes
            : parsed.Distinct().Order().ToList();
    }
}

/// <summary>Runs <see cref="RecurringSlotGenerator"/> at startup and once daily at 02:00 clinic time.</summary>
public sealed class RecurringSlotWorker(
    IServiceScopeFactory scopes,
    ClinicTime clinicTime,
    IConfiguration configuration,
    ILogger<RecurringSlotWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Slots:Recurring:Enabled", true))
            return;

        await RunAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(UntilNextRun(clinicTime.UtcNow, clinicTime.TimeZone), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await RunAsync(stoppingToken);
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var generator = ActivatorUtilities.CreateInstance<RecurringSlotGenerator>(scope.ServiceProvider);
            await generator.EnsureAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Recurring slot generation failed; will retry on next cycle.");
        }
    }

    public static TimeSpan UntilNextRun(DateTime utcNow, TimeZoneInfo timeZone)
    {
        var now = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        var local = TimeZoneInfo.ConvertTimeFromUtc(now, timeZone);
        var next = local.Date.AddHours(2);
        if (next <= local)
            next = next.AddDays(1);
        return next - local;
    }
}
