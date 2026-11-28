using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Infrastructure.Tests.Admission;

[TestClass]
public sealed class QuotaWindowTests
{
    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [TestMethod]
    public void ADayRunsFromMidnightToMidnight()
    {
        var window = QuotaWindow.For(QuotaPeriod.Daily, TimeZoneInfo.Utc, Utc(2026, 11, 28, 23, 59));

        Assert.AreEqual(Utc(2026, 11, 28), window.StartUtc);
        Assert.AreEqual(Utc(2026, 11, 29), window.ResetsAtUtc);
    }

    [TestMethod]
    [DataRow(23, DisplayName = "Monday")]
    [DataRow(29, DisplayName = "Sunday")]
    public void AWeekStartsOnMonday(int day)
    {
        var window = QuotaWindow.For(QuotaPeriod.Weekly, TimeZoneInfo.Utc, Utc(2026, 11, day, 8));

        Assert.AreEqual(Utc(2026, 11, 23), window.StartUtc);
        Assert.AreEqual(Utc(2026, 11, 30), window.ResetsAtUtc);
    }

    [TestMethod]
    public void AMonthRunsFromTheFirstAcrossAYearEnd()
    {
        var window = QuotaWindow.For(QuotaPeriod.Monthly, TimeZoneInfo.Utc, Utc(2026, 12, 31, 23));

        Assert.AreEqual(Utc(2026, 12, 1), window.StartUtc);
        Assert.AreEqual(Utc(2027, 1, 1), window.ResetsAtUtc);
    }

    [TestMethod]
    public void TheWindowFollowsTheConfiguredZoneRatherThanUtc()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        // 03:00 UTC on the 29th is still the evening of the 28th in New York.
        var window = QuotaWindow.For(QuotaPeriod.Daily, zone, Utc(2026, 11, 29, 3));

        Assert.AreEqual(Utc(2026, 11, 28, 5), window.StartUtc);
        Assert.AreEqual(Utc(2026, 11, 29, 5), window.ResetsAtUtc);
    }

    [TestMethod]
    public void ADayThatLosesAnHourToDaylightSavingIsTwentyThreeHours()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        var window = QuotaWindow.For(QuotaPeriod.Daily, zone, Utc(2027, 3, 14, 18));

        Assert.AreEqual(TimeSpan.FromHours(23), window.ResetsAtUtc - window.StartUtc);
    }

    [TestMethod]
    [DataRow("America/Havana", 2027, 3, 14, DisplayName = "Clocks skip midnight")]
    [DataRow("America/Havana", 2027, 11, 7, DisplayName = "Clocks repeat midnight")]
    public void AMidnightClockChangeStillStartsTheWindowAtTheFirstInstantOfTheDay(string zoneId, int year, int month, int day)
    {
        // Cuba changes its clocks at midnight. Operating systems carry slightly different rules for it, so this
        // asserts what must hold under any of them: the window opens exactly where that local day begins.
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);

        var window = QuotaWindow.For(QuotaPeriod.Daily, zone, Utc(year, month, day, 18));

        Assert.AreEqual(new DateTime(year, month, day), TimeZoneInfo.ConvertTime(window.StartUtc, zone).Date);
        Assert.AreEqual(new DateTime(year, month, day).AddDays(-1),
            TimeZoneInfo.ConvertTime(window.StartUtc.AddSeconds(-1), zone).Date);
        Assert.IsGreaterThan(window.StartUtc, window.ResetsAtUtc);
    }
}
