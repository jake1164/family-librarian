using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>How a source was searched: on its normal schedule, or as a supervised source whose copies need an approval.</summary>
public enum ProviderActivityMode
{
    Normal,
    Supervised
}

/// <summary>
/// What a latest-outcome row can say about the next check. Every value except <see cref="NotApplicable"/> is a statement
/// about a stored fact; none is inferred from a refresh, a clock or a configured interval.
/// </summary>
public static class ProviderNextCheck
{
    /// <summary>The row is not a lookup (a download is under way, say), so there is nothing to schedule.</summary>
    public const string NotApplicable = "NotApplicable";

    /// <summary>A lookup whose ledger row carries no next-check time. Some sources keep their own cooldown; none is claimed.</summary>
    public const string NoneRecorded = "NoneRecorded";

    /// <summary>The ledger row stored the earliest time the source may be asked again. It is not a promised run time.</summary>
    public const string EligibleFrom = "EligibleFrom";

    /// <summary>A supervised search failed and its stored automatic retry time is <c>NextCheckAtUtc</c>.</summary>
    public const string RetryDue = "RetryDue";

    /// <summary>A supervised search is never repeated automatically once it answered or its retries ran out.</summary>
    public const string NotAutomatic = "NotAutomatic";
}

/// <summary>
/// The newest recorded outcome for one source, one requested format and one search mode.
/// </summary>
/// <param name="LastRecordedAtUtc">When this outcome was recorded. For a failed attempt this is the attempt, not an answer.</param>
/// <param name="LastCompleteAnswerAtUtc">
/// When the source last answered a search completely (found copies, started a download, or was searched to the end and had
/// nothing). Null when no such answer is on record. A newer failed or incomplete attempt never replaces it.
/// </param>
/// <param name="RecordedCount">How many outcomes are on record for this source and format (supervised searches keep one).</param>
public sealed record ProviderLatestOutcome(
    Guid RequestFormatId,
    string MediaType,
    string ProviderId,
    string ProviderName,
    ProviderActivityMode Mode,
    string Outcome,
    string Summary,
    DateTimeOffset LastRecordedAtUtc,
    DateTimeOffset? LastCompleteAnswerAtUtc,
    string NextCheck,
    DateTimeOffset? NextCheckAtUtc,
    int RecordedCount);

/// <summary>One recorded lookup inside a group of identical results.</summary>
public sealed record ProviderHistoryEntry(
    Guid Id, DateTimeOffset AttemptedAtUtc, bool CompleteAnswer, DateTimeOffset? NextEligibleCheckAtUtc);

/// <summary>
/// Consecutive identical results for one source and format: the same outcome, the same words and the same completeness.
/// <see cref="Id"/> is the oldest record's id, which never changes as identical results arrive, so a screen can keep its
/// own state for the group while the group grows. The group carries its size and its two end records, not its members:
/// a group can hold thousands of lookups, so the members are read a page at a time (<see cref="ProviderHistoryEntries"/>)
/// between <see cref="Id"/> and <see cref="LastEntryId"/>. Every individual record stays reachable that way.
/// <see cref="CompleteAnswer"/> is shared by every member (it is part of what makes them identical);
/// <see cref="NewestNextEligibleCheckAtUtc"/> is the newest member's stored earliest-next-check time, null when none was stored.
/// </summary>
public sealed record ProviderHistoryGroup(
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

/// <summary>One page of a repeat group's records, newest first, with how many the group holds.</summary>
public sealed record ProviderHistoryEntries(
    IReadOnlyList<ProviderHistoryEntry> Entries, int Total, int Page, int PageSize);

public sealed record ProviderHistoryFilter(string? ProviderId, Guid? RequestFormatId, string? Outcome);

public sealed record ProviderFilterProvider(string ProviderId, string ProviderName);

public sealed record ProviderFilterFormat(Guid RequestFormatId, string MediaType);

/// <summary>What the filters can be set to, from the whole history, so a filter never offers a value that matches nothing.</summary>
public sealed record ProviderHistoryOptions(
    IReadOnlyList<ProviderFilterProvider> Providers,
    IReadOnlyList<ProviderFilterFormat> Formats,
    IReadOnlyList<string> Outcomes);

public sealed record ProviderHistoryPage(
    IReadOnlyList<ProviderHistoryGroup> Groups,
    int TotalGroups,
    int TotalRecords,
    int Page,
    int PageSize,
    ProviderHistoryOptions Options);

public sealed record ProviderActivity(IReadOnlyList<ProviderLatestOutcome> Latest, ProviderHistoryPage History);

/// <summary>A requested format as the projection needs it; its position is the order the page lists formats in.</summary>
public sealed record ProviderActivityFormat(Guid Id, string MediaType);

public static class ProviderActivityPaging
{
    public const int DefaultPageSize = 25;

    /// <summary>How many of a repeat group's records one request returns by default (the offered page sizes apply).</summary>
    public const int EntriesPageSize = DefaultPageSize;

    public static IReadOnlyList<int> PageSizes { get; } = [25, 50, 100];

    /// <summary>The longest provider id accepted as a filter.</summary>
    public const int MaximumProviderIdLength = 100;
}

/// <summary>
/// The names an outcome can have in the activity history: every stored outcome plus the two display-only values
/// <see cref="ProviderAttemptDisplay"/> derives. Used to validate the outcome filter by name; a number or a combination
/// is not an outcome.
/// </summary>
public static class ProviderActivityOutcomes
{
    public static IReadOnlyList<string> All { get; } =
    [
        .. Enum.GetNames<ProviderAttemptOutcome>(), ProviderAttemptDisplay.Finished, ProviderAttemptDisplay.MovedOn
    ];

    public static bool IsKnown(string outcome) => All.Contains(outcome, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The one order provider rows are put in: oldest first by time, with the id breaking ties. <see cref="Guid.CompareTo(Guid)"/>
/// compares a Guid's 16 bytes in RFC 4122 order, which is how PostgreSQL orders a <c>uuid</c>, so the projection and the
/// database query that pages a repeat group agree about which row is first even at the same instant (a PostgreSQL test pins this).
/// </summary>
public static class ProviderAttemptOrder
{
    public static int Compare(ProviderAttempt left, ProviderAttempt right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var byTime = left.AttemptedAtUtc.CompareTo(right.AttemptedAtUtc);
        return byTime != 0 ? byTime : left.Id.CompareTo(right.Id);
    }
}

/// <summary>
/// Turns a request's append-only provider ledger (and its supervised searches) into what an administrator reads first: one
/// latest outcome per source, format and search mode, and a history grouped so repeated identical results take one line.
/// Pure: it only reads what is stored and never reaches a source.
/// </summary>
/// <remarks>
/// The ledger is never changed or hidden. "Latest" is the newest row by time, then by id (ids are random, so the id only
/// makes ties deterministic). A failed or incomplete attempt is a newer row but not an answer, so
/// <see cref="ProviderLatestOutcome.LastCompleteAnswerAtUtc"/> keeps the last real finding beside it.
/// </remarks>
public static class ProviderActivityProjection
{
    private const string UnknownMediaType = "Other";

    /// <summary>
    /// Whether the source gave a complete answer to this lookup. Finding copies or starting a download is one. So is a lookup
    /// recorded as searched to the end with no eligible source (<see cref="ProviderAttempt.FoundNoEligibleSource"/>), whatever
    /// outcome it carries: the re-check records "every offered copy was tried and none worked" as <c>Failed</c> with that
    /// flag, which is a finished search even though the acquisition failed. A failed, blocked, paused, partial or deferred
    /// lookup without the flag did not answer, even when it reads "nothing found". This is about the search only; the
    /// outcome shown is still the acquisition's.
    /// </summary>
    public static bool IsCompleteAnswer(ProviderAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        return attempt.Outcome switch
        {
            ProviderAttemptOutcome.CandidatesFound or ProviderAttemptOutcome.Acquired or ProviderAttemptOutcome.Submitted => true,
            ProviderAttemptOutcome.NoMatch or ProviderAttemptOutcome.Failed => attempt.FoundNoEligibleSource,
            _ => false
        };
    }

    public static ProviderActivity Project(
        IReadOnlyList<ProviderAttempt> ledger,
        IReadOnlyDictionary<Guid, string> displayOutcomes,
        IReadOnlyList<SupervisedSearch> supervisedRecords,
        IReadOnlyList<ProviderActivityFormat> formats,
        Func<string, string> providerName,
        ProviderHistoryFilter filter,
        int page,
        int pageSize)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(displayOutcomes);
        ArgumentNullException.ThrowIfNull(supervisedRecords);
        ArgumentNullException.ThrowIfNull(formats);
        ArgumentNullException.ThrowIfNull(providerName);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (!ProviderActivityPaging.PageSizes.Contains(pageSize))
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "The page size must be one of the offered sizes.");
        }

        var mediaTypes = formats.ToDictionary(format => format.Id, format => format.MediaType);
        string MediaTypeOf(Guid formatId) => mediaTypes.GetValueOrDefault(formatId, UnknownMediaType);
        string DisplayOf(ProviderAttempt attempt) => displayOutcomes.GetValueOrDefault(attempt.Id, attempt.Outcome.ToString());

        var streams = ledger
            .GroupBy(attempt => (attempt.RequestFormatId, ProviderId: attempt.ProviderId.ToLowerInvariant()))
            .Select(stream => (stream.Key, Rows: stream.Order(Comparer<ProviderAttempt>.Create(ProviderAttemptOrder.Compare)).ToArray()))
            .ToArray();

        var latest = new List<ProviderLatestOutcome>();
        var groups = new List<ProviderHistoryGroup>();
        foreach (var (key, rows) in streams)
        {
            var newest = rows[^1];
            var lastAnswer = rows.Where(IsCompleteAnswer).Select(attempt => (DateTimeOffset?)attempt.AttemptedAtUtc).LastOrDefault();
            var (nextKind, nextAt) = NextCheckOf(newest);
            latest.Add(new ProviderLatestOutcome(
                key.RequestFormatId, MediaTypeOf(key.RequestFormatId), key.ProviderId, providerName(key.ProviderId),
                ProviderActivityMode.Normal, DisplayOf(newest), newest.Summary, newest.AttemptedAtUtc, lastAnswer,
                nextKind, nextAt, rows.Length));
            groups.AddRange(GroupRuns(key.RequestFormatId, key.ProviderId, rows, MediaTypeOf, providerName, DisplayOf));
        }

        foreach (var search in supervisedRecords
            .GroupBy(search => (search.RequestFormatId, ProviderId: search.ProviderId.ToLowerInvariant()))
            .Select(group => group.OrderByDescending(search => search.UpdatedAtUtc).ThenByDescending(search => search.Id).First()))
        {
            // A record exists from the moment a search is planned; it only says something once a search has ended.
            if (search.CompletedAtUtc is null && search.FailedAttempts == 0 && search.LastError is null)
            {
                continue;
            }

            latest.Add(SupervisedOutcome(search, MediaTypeOf(search.RequestFormatId), providerName(search.ProviderId.ToLowerInvariant())));
        }

        var formatOrder = formats.Select((format, index) => (format.Id, index)).ToDictionary(item => item.Id, item => item.index);
        var orderedLatest = latest
            .OrderBy(item => formatOrder.GetValueOrDefault(item.RequestFormatId, int.MaxValue))
            .ThenBy(item => item.ProviderName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ProviderId, StringComparer.Ordinal)
            .ThenBy(item => item.Mode)
            .ToArray();

        return new ProviderActivity(orderedLatest, PageHistory(groups, formats, providerName, filter, page, pageSize));
    }

    private static (string Kind, DateTimeOffset? At) NextCheckOf(ProviderAttempt newest)
    {
        if (newest.NextEligibleCheckAtUtc is { } eligible)
        {
            return (ProviderNextCheck.EligibleFrom, eligible);
        }

        return newest.Outcome is ProviderAttemptOutcome.NoMatch or ProviderAttemptOutcome.CandidatesFound or
            ProviderAttemptOutcome.Failed or ProviderAttemptOutcome.Blocked or ProviderAttemptOutcome.Paused
            ? (ProviderNextCheck.NoneRecorded, null)
            : (ProviderNextCheck.NotApplicable, null);
    }

    private static ProviderLatestOutcome SupervisedOutcome(SupervisedSearch search, string mediaType, string name)
    {
        // UpdatedAtUtc is the time of the last search that ended, answer or failure; CompletedAtUtc is the last complete
        // answer. A failure after an answer leaves the answer (and its copies) in place.
        var failed = search.LastError is not null;
        var outcome = failed
            ? nameof(ProviderAttemptOutcome.Failed)
            : search.CandidateCount > 0 ? nameof(ProviderAttemptOutcome.CandidatesFound) : nameof(ProviderAttemptOutcome.NoMatch);
        var summary = failed
            ? search.LastError!
            : search.CandidateCount switch
            {
                0 => "Nothing was found.",
                1 => "1 copy was found.",
                var count => $"{count} copies were found."
            };
        var (kind, at) = failed && search.NextAttemptAtUtc is { } retry
            ? (ProviderNextCheck.RetryDue, (DateTimeOffset?)retry)
            : (ProviderNextCheck.NotAutomatic, null);
        return new ProviderLatestOutcome(
            search.RequestFormatId, mediaType, search.ProviderId.ToLowerInvariant(), name, ProviderActivityMode.Supervised,
            outcome, summary, search.UpdatedAtUtc, search.CompletedAtUtc, kind, at, 1);
    }

    /// <summary>Consecutive rows with the same display outcome, words and completeness become one group; any other row ends it.</summary>
    private static IEnumerable<ProviderHistoryGroup> GroupRuns(
        Guid formatId, string providerId, ProviderAttempt[] oldestFirst, Func<Guid, string> mediaTypeOf,
        Func<string, string> providerName, Func<ProviderAttempt, string> displayOf)
    {
        var run = new List<ProviderAttempt>();
        string? runOutcome = null;
        foreach (var row in oldestFirst)
        {
            var outcome = displayOf(row);
            if (run.Count > 0 && (outcome != runOutcome || row.Summary != run[0].Summary ||
                IsCompleteAnswer(row) != IsCompleteAnswer(run[0])))
            {
                yield return Close(formatId, providerId, run, runOutcome!, mediaTypeOf, providerName);
                run.Clear();
            }

            run.Add(row);
            runOutcome = outcome;
        }

        if (run.Count > 0)
        {
            yield return Close(formatId, providerId, run, runOutcome!, mediaTypeOf, providerName);
        }
    }

    private static ProviderHistoryGroup Close(
        Guid formatId, string providerId, List<ProviderAttempt> run, string outcome, Func<Guid, string> mediaTypeOf,
        Func<string, string> providerName) => new(
            run[0].Id, run[^1].Id, formatId, mediaTypeOf(formatId), providerId, providerName(providerId), outcome,
            run[0].Summary, run[0].AttemptedAtUtc, run[^1].AttemptedAtUtc, run.Count, IsCompleteAnswer(run[0]),
            run[^1].NextEligibleCheckAtUtc);

    /// <summary>One stored lookup as a history entry, with the same completeness rule the grouping used.</summary>
    public static ProviderHistoryEntry ToEntry(ProviderAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        return new ProviderHistoryEntry(attempt.Id, attempt.AttemptedAtUtc, IsCompleteAnswer(attempt), attempt.NextEligibleCheckAtUtc);
    }

    private static ProviderHistoryPage PageHistory(
        List<ProviderHistoryGroup> groups, IReadOnlyList<ProviderActivityFormat> formats, Func<string, string> providerName,
        ProviderHistoryFilter filter, int page, int pageSize)
    {
        var options = new ProviderHistoryOptions(
            [.. groups.Select(group => group.ProviderId).Distinct(StringComparer.Ordinal)
                .Select(id => new ProviderFilterProvider(id, providerName(id)))
                .OrderBy(provider => provider.ProviderName, StringComparer.OrdinalIgnoreCase)],
            [.. formats.Where(format => groups.Any(group => group.RequestFormatId == format.Id))
                .Select(format => new ProviderFilterFormat(format.Id, format.MediaType))],
            [.. ProviderActivityOutcomes.All.Where(outcome =>
                groups.Any(group => string.Equals(group.Outcome, outcome, StringComparison.Ordinal)))]);

        var wanted = groups.Where(group =>
            (filter.ProviderId is null || string.Equals(group.ProviderId, filter.ProviderId, StringComparison.OrdinalIgnoreCase)) &&
            (filter.RequestFormatId is null || group.RequestFormatId == filter.RequestFormatId) &&
            (filter.Outcome is null || string.Equals(group.Outcome, filter.Outcome, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(group => group.LastAtUtc)
            .ThenByDescending(group => group.Id)
            .ToArray();

        // A page past the end (the filter narrowed, or a live refresh) shows the last page rather than an empty one.
        var lastPage = Math.Max(1, (int)Math.Ceiling(wanted.Length / (double)pageSize));
        var effectivePage = Math.Min(page, lastPage);
        return new ProviderHistoryPage(
            [.. wanted.Skip((effectivePage - 1) * pageSize).Take(pageSize)],
            wanted.Length,
            wanted.Sum(group => group.Count),
            effectivePage,
            pageSize,
            options);
    }
}
