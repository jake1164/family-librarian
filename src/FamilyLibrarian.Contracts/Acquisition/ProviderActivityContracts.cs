namespace FamilyLibrarian.Contracts.Acquisition;

// Administrator-only: none of this is part of any requester response.

/// <summary>
/// A request's provider activity as an administrator reads it: the latest outcome per source, format and search mode, then
/// the grouped, filtered, paged history behind them.
/// </summary>
public sealed record ProviderActivityResponse(
    IReadOnlyList<ProviderLatestOutcomeResponse> Latest,
    ProviderHistoryResponse History);

/// <param name="Mode"><c>Normal</c> or <c>Supervised</c>.</param>
/// <param name="Outcome">A <c>ProviderAttempt</c> outcome name, or the display values <c>Finished</c> / <c>MovedOn</c>.</param>
/// <param name="LastRecordedAtUtc">When this outcome was recorded; for a failure this is the attempt, not an answer.</param>
/// <param name="LastCompleteAnswerAtUtc">When the source last answered completely; null when none is on record.</param>
/// <param name="NextCheck">
/// <c>EligibleFrom</c> (stored earliest time, not a promised run), <c>RetryDue</c> (supervised retry), <c>NotAutomatic</c>,
/// <c>NoneRecorded</c> or <c>NotApplicable</c>. <paramref name="NextCheckAtUtc"/> is set only for the first two.
/// </param>
public sealed record ProviderLatestOutcomeResponse(
    Guid RequestFormatId,
    string MediaType,
    string ProviderId,
    string ProviderName,
    string Mode,
    string Outcome,
    string Summary,
    DateTimeOffset LastRecordedAtUtc,
    DateTimeOffset? LastCompleteAnswerAtUtc,
    string NextCheck,
    DateTimeOffset? NextCheckAtUtc,
    int RecordedCount);

public sealed record ProviderHistoryResponse(
    IReadOnlyList<ProviderHistoryGroupResponse> Groups,
    int TotalGroups,
    int TotalRecords,
    int Page,
    int PageSize,
    ProviderHistoryOptionsResponse Options);

/// <summary>
/// Consecutive identical results for one source and format; <paramref name="Id"/> is the oldest record's id and
/// <paramref name="LastEntryId"/> the newest's. The members are not here: a group can hold thousands, so they are read a page
/// at a time from the group's entries endpoint using these two ids.
/// </summary>
public sealed record ProviderHistoryGroupResponse(
    Guid Id,
    Guid LastEntryId,
    Guid RequestFormatId,
    string MediaType,
    string ProviderId,
    string ProviderName,
    string Outcome,
    string Summary,
    DateTimeOffset FirstAtUtc,
    DateTimeOffset LastAtUtc,
    int Count,
    bool CompleteAnswer,
    DateTimeOffset? NewestNextEligibleCheckAtUtc);

/// <summary>One page of a repeat group's records, newest first; <paramref name="Total"/> is how many the group holds.</summary>
public sealed record ProviderHistoryEntriesResponse(
    IReadOnlyList<ProviderHistoryEntryResponse> Entries, int Total, int Page, int PageSize);

public sealed record ProviderHistoryEntryResponse(
    Guid Id, DateTimeOffset AttemptedAtUtc, bool CompleteAnswer, DateTimeOffset? NextEligibleCheckAtUtc);

public sealed record ProviderHistoryOptionsResponse(
    IReadOnlyList<ProviderFilterProviderResponse> Providers,
    IReadOnlyList<ProviderFilterFormatResponse> Formats,
    IReadOnlyList<string> Outcomes);

public sealed record ProviderFilterProviderResponse(string ProviderId, string ProviderName);

public sealed record ProviderFilterFormatResponse(Guid RequestFormatId, string MediaType);

/// <summary>The history's paging choices, shared by the host and the page: 25 by default, with 25, 50 and 100 offered.</summary>
public static class ProviderActivityQuery
{
    public const int DefaultPageSize = 25;

    public static IReadOnlyList<int> PageSizes { get; } = [25, 50, 100];
}
