using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Admission;

/// <summary>
/// The calendar window a quota is counted in, in the configured time zone: a day starts at 00:00, a week on Monday and a
/// month on its first day. Windows are fixed, not rolling, so everyone can be told the moment their allowance resets.
/// </summary>
public readonly record struct QuotaWindow(DateTimeOffset StartUtc, DateTimeOffset ResetsAtUtc)
{
    public static QuotaWindow For(QuotaPeriod period, TimeZoneInfo zone, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, zone).DateTime);
        var (start, next) = period switch
        {
            QuotaPeriod.Daily => (today, today.AddDays(1)),
            QuotaPeriod.Weekly => WeekOf(today),
            QuotaPeriod.Monthly => (new DateOnly(today.Year, today.Month, 1), new DateOnly(today.Year, today.Month, 1).AddMonths(1)),
            _ => throw new ArgumentOutOfRangeException(nameof(period), period, "Unknown quota period.")
        };
        return new QuotaWindow(StartOfDayUtc(start, zone), StartOfDayUtc(next, zone));
    }

    private static (DateOnly Start, DateOnly Next) WeekOf(DateOnly day)
    {
        var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        return (monday, monday.AddDays(7));
    }

    private static DateTimeOffset StartOfDayUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A few zones move their clocks forward at midnight, so 00:00 does not exist that day.
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        // When clocks go back across midnight, the window starts at the first of the two.
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
