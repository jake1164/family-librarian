using FamilyLibrarian.Contracts.Acquisition;

namespace FamilyLibrarian.Web.Client.Pages.Admin;

/// <summary>The words for one recorded lookup in the provider history; times are stored facts, never guessed.</summary>
internal static class ProviderHistoryText
{
    public static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);

    public static string Entry(ProviderHistoryEntryResponse entry) =>
        Describe(entry.AttemptedAtUtc, entry.CompleteAnswer, entry.NextEligibleCheckAtUtc);

    /// <summary>The line for a group of one: its only record's facts, as the group carries them.</summary>
    public static string Single(ProviderHistoryGroupResponse group) =>
        Describe(group.LastAtUtc, group.CompleteAnswer, group.NewestNextEligibleCheckAtUtc);

    private static string Describe(DateTimeOffset at, bool complete, DateTimeOffset? next) =>
        $"{Time(at)} · {(complete ? "complete answer" : "not a complete answer")}" +
        (next is { } eligible ? $" · earliest next check {Time(eligible)}" : string.Empty);
}
