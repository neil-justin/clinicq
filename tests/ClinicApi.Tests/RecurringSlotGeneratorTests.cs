using ClinicApi.Slots;

namespace ClinicApi.Tests;

public class RecurringSlotGeneratorTests
{
    private static readonly TimeZoneInfo Manila = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
    private static readonly Guid DoctorA = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid DoctorB = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Fact]
    public void Plan_CoversEveryDayIncludingWeekendsForEachDoctor()
    {
        var nowUtc = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var planned = RecurringSlotSchedule.Plan(
            Manila,
            new DateOnly(2027, 1, 1),
            nowUtc,
            [DoctorA, DoctorB],
            RecurringSlotSchedule.DefaultTimes,
            daysAhead: 60);

        Assert.Equal(600, planned.Count);
        Assert.Contains(planned, slot => slot.StartsAtUtc == new DateTime(2027, 1, 2, 1, 0, 0, DateTimeKind.Utc));
        Assert.Contains(planned, slot => slot.StartsAtUtc == new DateTime(2027, 1, 3, 6, 0, 0, DateTimeKind.Utc));
        Assert.Equal(60, planned.Select(slot => slot.StartsAtUtc.AddHours(8).Date).Distinct().Count());
    }

    [Fact]
    public void Plan_SkipsTodaySlotsThatAlreadyStartedAndIsDeterministic()
    {
        var nowUtc = new DateTime(2027, 1, 1, 2, 30, 0, DateTimeKind.Utc); // 10:30 Manila
        var first = RecurringSlotSchedule.Plan(
            Manila,
            new DateOnly(2027, 1, 1),
            nowUtc,
            [DoctorA],
            RecurringSlotSchedule.DefaultTimes,
            daysAhead: 1);
        var second = RecurringSlotSchedule.Plan(
            Manila,
            new DateOnly(2027, 1, 1),
            nowUtc,
            [DoctorA],
            RecurringSlotSchedule.DefaultTimes,
            daysAhead: 1);

        Assert.Equal(
            [new DateTime(2027, 1, 1, 3, 0, 0, DateTimeKind.Utc),
             new DateTime(2027, 1, 1, 6, 0, 0, DateTimeKind.Utc),
             new DateTime(2027, 1, 1, 7, 0, 0, DateTimeKind.Utc)],
            first.Select(slot => slot.StartsAtUtc).ToArray());
        Assert.Equal(first, second);
    }

    [Fact]
    public void Plan_GeneratesStableIdsPerDoctorAndTime()
    {
        var first = RecurringSlotSchedule.SlotId(DoctorA, new DateTime(2027, 1, 2, 1, 0, 0, DateTimeKind.Utc));
        var again = RecurringSlotSchedule.SlotId(DoctorA, new DateTime(2027, 1, 2, 1, 0, 0, DateTimeKind.Utc));
        var otherDoctor = RecurringSlotSchedule.SlotId(DoctorB, new DateTime(2027, 1, 2, 1, 0, 0, DateTimeKind.Utc));
        var otherTime = RecurringSlotSchedule.SlotId(DoctorA, new DateTime(2027, 1, 2, 2, 0, 0, DateTimeKind.Utc));

        Assert.Equal(first, again);
        Assert.NotEqual(first, otherDoctor);
        Assert.NotEqual(first, otherTime);
    }

    [Fact]
    public void UntilNextRun_TargetsTwoAmClinicTime()
    {
        var utc = new DateTime(2027, 1, 1, 17, 0, 0, DateTimeKind.Utc); // 01:00 Jan 2 Manila

        var delay = RecurringSlotWorker.UntilNextRun(utc, Manila);

        Assert.Equal(TimeSpan.FromHours(1), delay);
    }
}
