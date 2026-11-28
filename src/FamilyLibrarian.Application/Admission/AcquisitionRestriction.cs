using System.Globalization;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Admission;

public enum AcquisitionRestrictionCode
{
    NewRequestsPaused,
    UserQuota,
    GlobalQuota,
    UserOutstanding,
    GlobalOutstanding
}

/// <summary>
/// Why new acquisition work cannot be accepted. <see cref="Message"/> is safe to show the person asking: a system-wide
/// restriction never states household counts or anything about another member.
/// </summary>
public sealed record AcquisitionRestriction(AcquisitionRestrictionCode Code, string Message, DateTimeOffset? ResetsAtUtc = null)
{
    public static AcquisitionRestriction Paused() => new(
        AcquisitionRestrictionCode.NewRequestsPaused,
        "New requests are paused by your librarian. Books already in the library are still available, and requests already accepted are kept.");

    public static AcquisitionRestriction UserQuota(
        AcquisitionQuota quota, int used, int needed, DateTimeOffset resetsAtUtc, TimeZoneInfo zone, bool aboutViewer)
    {
        var whose = aboutViewer ? "Your account" : "That account";
        if (quota.Limit == 0)
        {
            return new(AcquisitionRestrictionCode.UserQuota, $"{whose} can't make new requests at the moment.");
        }

        var remaining = Math.Max(0, quota.Limit - used);
        var shortfall = remaining > 0
            ? $"This needs {needed} requests but only {remaining} of {quota.Limit} is left this {Noun(quota.Period)}. Ask for one format, or wait."
            : $"{whose} has used all {quota.Limit} new requests for this {Noun(quota.Period)}.";
        return new(AcquisitionRestrictionCode.UserQuota, $"{shortfall} The allowance resets {When(resetsAtUtc, zone)}.", resetsAtUtc);
    }

    public static AcquisitionRestriction GlobalQuota(
        AcquisitionQuota quota, int used, DateTimeOffset resetsAtUtc, TimeZoneInfo zone)
    {
        var reason = quota.Limit - used > 0
            ? $"The family library doesn't have room for both formats in this {Noun(quota.Period)}'s requests. Ask for one format, or wait."
            : $"The family library has reached its limit of new requests for this {Noun(quota.Period)}.";
        return new(AcquisitionRestrictionCode.GlobalQuota, $"{reason} It resets {When(resetsAtUtc, zone)}.", resetsAtUtc);
    }

    public static AcquisitionRestriction UserOutstanding(CapacityLimit limit, int used, bool aboutViewer)
    {
        var whose = aboutViewer ? "You have" : "That account has";
        return new(AcquisitionRestrictionCode.UserOutstanding,
            $"{whose} {used} of {limit.Limit} allowed requests still in progress (ebook and audiobook count separately). " +
            "Wait for one to finish, or cancel one that is no longer wanted.");
    }

    public static AcquisitionRestriction GlobalOutstanding() => new(
        AcquisitionRestrictionCode.GlobalOutstanding,
        "The family library is working on as many requests as it allows right now. Please try again after some have finished.");

    public static string Noun(QuotaPeriod period) => period switch
    {
        QuotaPeriod.Daily => "day",
        QuotaPeriod.Weekly => "week",
        _ => "month"
    };

    private static string When(DateTimeOffset utc, TimeZoneInfo zone) =>
        $"{TimeZoneInfo.ConvertTime(utc, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} ({zone.Id})";
}
