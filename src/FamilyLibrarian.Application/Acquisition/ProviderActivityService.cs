using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Loads what a request's provider activity page needs and hands it to <see cref="ProviderActivityProjection"/>. Reads
/// only: no source is contacted, nothing is written, and nothing the ledger holds is removed or hidden.
/// </summary>
/// <remarks>
/// What is bounded: the response. A page is at most the requested number of groups, none of them carrying its members, and
/// a group's members are read one page at a time (<see cref="GetGroupEntriesAsync"/>) straight from the database by range.
/// What is not: <see cref="GetAsync"/> still reads the request's own ledger rows, once, to find the groups. A group is a run
/// of consecutive rows with the same <i>display</i> outcome, and the display outcome of a row depends on later rows and on
/// the current state of its download job, so it cannot be paged in SQL without porting that rule to SQL or storing the
/// run key; either is a larger change than this slice. The read is one indexed, untracked query over one request's rows.
/// </remarks>
public sealed class ProviderActivityService(
    IRequestRepository requests,
    IProviderAttemptRepository attempts,
    IProviderAcquisitionJobStore providerJobs,
    ISupervisedSearchStore searchRecords,
    IExternalProviderStore externalProviders)
{
    /// <summary>The built-in source whose id is not what an administrator would call it.</summary>
    private const string GutenbergProviderId = "gutendex";

    /// <summary>
    /// One page of a repeat group's records, newest first. <paramref name="groupId"/> and <paramref name="lastEntryId"/> are the
    /// group's two end records as the history page named them. Reads only that page and a count; null when either record is
    /// not part of this request, they are not the same format and source, or they are out of order.
    /// </summary>
    public async Task<ProviderHistoryEntries?> GetGroupEntriesAsync(
        Guid requestId, Guid groupId, Guid lastEntryId, int page, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (!ProviderActivityPaging.PageSizes.Contains(pageSize))
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "The page size must be one of the offered sizes.");
        }

        var run = await attempts.ListRunPageAsync(requestId, groupId, lastEntryId, page, pageSize, cancellationToken);
        return run is null
            ? null
            : new ProviderHistoryEntries([.. run.Rows.Select(ProviderActivityProjection.ToEntry)], run.Total, run.Page, pageSize);
    }

    /// <summary>Null when the request does not exist.</summary>
    public async Task<ProviderActivity?> GetAsync(
        Guid requestId, ProviderHistoryFilter filter, int page, int pageSize, CancellationToken cancellationToken)
    {
        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
        {
            return null;
        }

        var ledger = await attempts.ListLedgerForHistoryAsync(requestId, cancellationToken);
        var displayOutcomes = ProviderAttemptDisplay.Derive(
            ledger,
            await providerJobs.ListAttemptJobFactsAsync(
                [.. ledger.Where(attempt => attempt.ProviderAcquisitionJobId != null).Select(attempt => attempt.ProviderAcquisitionJobId!.Value)],
                cancellationToken));

        // Only the current cycle's searches describe the request as it stands; an earlier cycle's belong to an earlier ask.
        var cycle = SupervisedSearchService.CycleStartedAtUtc(request);
        var supervised = (await searchRecords.ListForRequestAsync(requestId, cancellationToken))
            .Where(search => search.CycleStartedAtUtc == cycle)
            .ToArray();

        var names = (await externalProviders.ListAsync(cancellationToken))
            .GroupBy(provider => provider.ProviderId.ToLowerInvariant())
            .ToDictionary(group => group.Key, group => group.First().DisplayName);
        string NameOf(string providerId) => names.TryGetValue(providerId, out var name)
            ? name
            : providerId == GutenbergProviderId ? "Project Gutenberg" : providerId;

        return ProviderActivityProjection.Project(
            ledger, displayOutcomes, supervised,
            [.. request.Formats.Select(format => new ProviderActivityFormat(format.Id, format.MediaType.ToString()))],
            NameOf, filter, page, pageSize);
    }
}
