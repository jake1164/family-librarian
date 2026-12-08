using System.Diagnostics;
using System.Text.RegularExpressions;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Conversation;

/// <summary>The caller has no authenticated Family Librarian identity in this scope.</summary>
public sealed class ConversationUnauthenticatedException() : Exception("No authenticated user for this conversation operation.");

public sealed record ConversationSearchResult(
    IReadOnlyList<ConversationChoiceRef> Choices, bool SomeSourcesUnavailable, IReadOnlyList<BookCandidate> Candidates);

/// <param name="Incomplete">The check ran out of time (or the catalog could not be reached), so "not in the library" is unknown, not a finding.</param>
public sealed record ConversationLibraryResult(
    string Title, string Authors, IReadOnlyList<string> OwnedFormats, bool SourcesUnavailable, bool Incomplete = false);

/// <summary>The complete action surface of a conversation. See <see cref="ConversationBookTools"/>.</summary>
public interface IConversationTools
{
    Task<ConversationSearchResult> SearchBooksAsync(string text, int maxChoices, CancellationToken cancellationToken);

    Task<string?> GetBookDetailsAsync(ConversationChoiceRef choice, CancellationToken cancellationToken);

    Task<IReadOnlyList<BookRequestView>> GetMyRequestsAsync(CancellationToken cancellationToken);

    Task<ConversationLibraryResult?> CheckLibraryAsync(string text, CancellationToken cancellationToken);

    /// <summary>
    /// The same read-only library check for one already-offered catalog record, found by its provider and id instead of by a text
    /// search, so "is it available" is about that book and not whichever record a search ranks first. Null when its details cannot be read.
    /// </summary>
    Task<ConversationLibraryResult?> CheckLibraryForChoiceAsync(ConversationChoiceRef choice, CancellationToken cancellationToken);

    Task<Guid?> ResolveWorkAsync(ConversationChoiceRef choice, CancellationToken cancellationToken);

    /// <summary>Which book sits at a position in a series (null lists the series in order), from series facts already in the catalog.</summary>
    Task<SeriesLookupResult> FindSeriesBooksAsync(
        string seriesName, decimal? position, string? afterTitle, int maxBooks, CancellationToken cancellationToken);

    Task<CreateBookRequestResult> CreateBookRequestAsync(
        Guid workId, IReadOnlyList<RequestMediaType> formats, CancellationToken cancellationToken);
}

/// <summary>
/// The whole set of things a conversation may do, and nothing else: search the catalog, read a book's details, look up
/// series, check the shared library, list the caller's own requests, and create an ordinary book request. Each operation
/// requires an authenticated principal in the current scope and uses the same Application services the web pages use.
/// </summary>
/// <remarks>
/// There is intentionally no operation here for approving or discarding files, overriding security holds, publishing,
/// manual import, acquisition, account or settings changes. A test pins this class's dependencies to the allow-list so
/// adding such a capability is a deliberate, reviewed change, never a side effect.
/// </remarks>
public sealed partial class ConversationBookTools(
    ICurrentUser currentUser,
    ICatalogSearchService search,
    IActiveMetadataProviderResolver providers,
    CatalogWorkResolver works,
    BookRequestService requests,
    ICandidateAvailabilityService availability,
    SeriesPositionService series,
    IConversationDiagnostics? diagnostics = null,
    ConversationTimeBudgets? budgets = null) : IConversationTools
{
    private readonly ConversationTimeBudgets timeBudgets = budgets ?? ConversationTimeBudgets.Default;

    private const int MaxDescriptionLength = 400;

    public async Task<ConversationSearchResult> SearchBooksAsync(string text, int maxChoices, CancellationToken cancellationToken)
    {
        RequireUser();
        var query = new BookSearchQuery(text.Length > CatalogSearchLimits.MaximumQueryLength ? text[..CatalogSearchLimits.MaximumQueryLength] : text);
        if (!CatalogSearchLimits.IsValidQueryText(query.Text))
        {
            return new ConversationSearchResult([], false, []);
        }

        var started = Stopwatch.GetTimestamp();
        var outcome = await WithinBudgetAsync(token => search.SearchAsync(query, token), timeBudgets.Search, cancellationToken);
        diagnostics?.StepCompleted(ConversationSteps.CatalogSearch, Stopwatch.GetElapsedTime(started), outcome is null ? "timed-out" : "ok");
        if (outcome is null)
        {
            // Out of time: say the sources did not answer, rather than report an empty catalog.
            return new ConversationSearchResult([], true, []);
        }

        var candidates = outcome.Candidates.Take(maxChoices).ToArray();
        var choices = candidates
            .Where(candidate => candidate.ExternalId.Length is > 0 and <= ConversationState.MaxFieldLength)
            .Select(candidate => new ConversationChoiceRef(
                candidate.ProviderId,
                candidate.ExternalId,
                ConversationState.Clip(candidate.Title),
                ConversationState.Clip(string.Join(", ", candidate.Authors.Take(3))),
                ConversationState.Clip(DescribeCandidate(candidate)),
                PrimarySeriesName(candidate)))
            .ToArray();
        return new ConversationSearchResult(choices, outcome.Providers.Any(provider => !provider.Succeeded), candidates);
    }

    public async Task<string?> GetBookDetailsAsync(ConversationChoiceRef choice, CancellationToken cancellationToken)
    {
        RequireUser();
        var provider = await providers.FindActiveProviderAsync(choice.ProviderId, cancellationToken);
        if (provider is null)
        {
            return null;
        }

        BookCandidate? candidate;
        var started = Stopwatch.GetTimestamp();
        try
        {
            candidate = await WithinBudgetAsync(
                async token => new Found<BookCandidate>(await provider.GetDetailsAsync(choice.ExternalId, token)), timeBudgets.Details, cancellationToken) is { } found
                ? found.Value
                : null;
            diagnostics?.StepCompleted(ConversationSteps.BookDetails, Stopwatch.GetElapsedTime(started), candidate is null ? "none" : "ok");
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }

        return candidate is null ? null : DescribeDetails(candidate);
    }

    /// <summary>The caller's own requests only, newest activity first (the repository scopes the query to the principal).</summary>
    public async Task<IReadOnlyList<BookRequestView>> GetMyRequestsAsync(CancellationToken cancellationToken)
    {
        RequireUser();
        return await requests.ListMineAsync(cancellationToken);
    }

    /// <summary>Whether the household library already has the closest catalog match, per format. Household-shared (D-10).</summary>
    public async Task<ConversationLibraryResult?> CheckLibraryAsync(string text, CancellationToken cancellationToken)
    {
        RequireUser();
        var found = await SearchBooksAsync(text, 1, cancellationToken);
        if (found.Candidates.Count == 0)
        {
            // Nothing found because the sources did not answer is not the same as "not in the catalog".
            return found.SomeSourcesUnavailable ? new ConversationLibraryResult(text, string.Empty, [], true, Incomplete: true) : null;
        }

        return await CheckCandidateAsync(found.Candidates[0], found.SomeSourcesUnavailable, cancellationToken);
    }

    /// <summary>Checks the library for the catalog record behind an offered choice, read by its provider and id (see the interface).</summary>
    public async Task<ConversationLibraryResult?> CheckLibraryForChoiceAsync(ConversationChoiceRef choice, CancellationToken cancellationToken)
    {
        RequireUser();
        var provider = await providers.FindActiveProviderAsync(choice.ProviderId, cancellationToken);
        if (provider is null)
        {
            return null;
        }

        BookCandidate? candidate;
        try
        {
            candidate = await WithinBudgetAsync(
                async token => new Found<BookCandidate>(await provider.GetDetailsAsync(choice.ExternalId, token)), timeBudgets.Details, cancellationToken) is { } found
                ? found.Value
                : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            candidate = null;
        }

        // Details that cannot be read are "unknown", never "not in the library": say the check could not finish.
        return candidate is null
            ? new ConversationLibraryResult(choice.Title, choice.Authors, [], true, Incomplete: true)
            : await CheckCandidateAsync(candidate, sourcesUnavailable: false, cancellationToken);
    }

    private async Task<ConversationLibraryResult> CheckCandidateAsync(BookCandidate candidate, bool sourcesUnavailable, CancellationToken cancellationToken)
    {
        var identity = new BookIdentity(
            candidate.Title,
            candidate.Authors.Count > 0 ? candidate.Authors[0] : null,
            candidate.Editions.Select(edition => edition.Isbn13).OfType<string>().Distinct().ToArray());
        var started = Stopwatch.GetTimestamp();
        var result = await WithinBudgetAsync(token => availability.GetAvailabilityAsync(identity, token, AvailabilityScope.LibraryOnly), timeBudgets.Availability, cancellationToken);
        diagnostics?.StepCompleted(ConversationSteps.LibraryAvailability, Stopwatch.GetElapsedTime(started), result is null ? "timed-out" : "ok");
        if (result is null)
        {
            return new ConversationLibraryResult(candidate.Title, string.Join(", ", candidate.Authors.Take(3)), [], true, Incomplete: true);
        }

        var owned = new List<string>();
        if (result.Ebook.Any(option => option.OptionKind == OptionKind.Owned)) owned.Add("ebook");
        if (result.Audiobook.Any(option => option.OptionKind == OptionKind.Owned)) owned.Add("audiobook");
        return new ConversationLibraryResult(candidate.Title, string.Join(", ", candidate.Authors.Take(3)), owned, sourcesUnavailable);
    }

    /// <summary>The series the catalog marks primary for this book, else its first, so a follow-up can ask about that series.</summary>
    private static string? PrimarySeriesName(BookCandidate candidate)
    {
        var series = candidate.Series.FirstOrDefault(entry => entry.IsPrimary) ?? (candidate.Series.Count > 0 ? candidate.Series[0] : null);
        return string.IsNullOrWhiteSpace(series?.Name) ? null : ConversationState.Clip(series.Name.Trim());
    }

    public async Task<SeriesLookupResult> FindSeriesBooksAsync(
        string seriesName, decimal? position, string? afterTitle, int maxBooks, CancellationToken cancellationToken)
    {
        RequireUser();
        var started = Stopwatch.GetTimestamp();
        var result = await WithinBudgetAsync(token => series.FindAsync(seriesName, position, afterTitle, maxBooks, token), timeBudgets.Search, cancellationToken);
        diagnostics?.StepCompleted(ConversationSteps.SeriesLookup, Stopwatch.GetElapsedTime(started), result is null ? "timed-out" : result.Kind.ToString());

        // Out of time reads as "not a series we know", which falls back to an ordinary (also time-boxed) search.
        return result ?? new SeriesLookupResult(SeriesLookupKind.NotFound, null, [], [], []);
    }

    /// <summary>Resolves a search result to a catalog Work, exactly as the web page's "request" action does.</summary>
    public async Task<Guid?> ResolveWorkAsync(ConversationChoiceRef choice, CancellationToken cancellationToken)
    {
        RequireUser();
        try
        {
            // Two people asking for the same new book at the same moment take turns inside the resolver's catalog write scope,
            // which serializes writers across processes, so the second finds the first's record.
            return (await works.ResolveAsync(choice.ProviderId, choice.ExternalId, cancellationToken)).Work.Id;
        }
        catch (Exception exception) when (exception is CatalogResolutionException or ArgumentException
            or HttpRequestException or System.Text.Json.JsonException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>
    /// Creates an ordinary Family Librarian request through <see cref="BookRequestService"/>: the same validation, duplicate and
    /// owned-library checks, readiness checks and approval workflow as the web UI. Never confirms a duplicate or owned warning.
    /// </summary>
    public Task<CreateBookRequestResult> CreateBookRequestAsync(
        Guid workId, IReadOnlyList<RequestMediaType> formats, CancellationToken cancellationToken)
    {
        RequireUser();
        return requests.CreateAsync(workId, formats, note: null, confirmDuplicate: false, confirmOwned: false, cancellationToken);
    }

    private Guid RequireUser() => currentUser.UserId ?? throw new ConversationUnauthenticatedException();

    /// <summary>Lets <see cref="WithinBudgetAsync"/> tell "the call returned nothing" from "we stopped waiting".</summary>
    private sealed record Found<T>(T? Value) where T : class;

    /// <summary>
    /// Runs a slow lookup for at most <paramref name="budget"/>. On timeout the lookup is asked to stop and we stop waiting for it
    /// even if it ignores that, returning null. Only the caller's own cancellation propagates.
    /// </summary>
    private static async Task<T?> WithinBudgetAsync<T>(Func<CancellationToken, Task<T>> work, TimeSpan budget, CancellationToken cancellationToken)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(budget);
        try
        {
            var result = await work(limited.Token).WaitAsync(budget, cancellationToken);
            // WaitAsync can return an already-completed lookup without observing caller cancellation.
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public static string DescribeCandidate(BookCandidate candidate)
    {
        var parts = new List<string>();
        if (candidate.PublicationDate is { } date) parts.Add(date.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var series = candidate.Series.FirstOrDefault(entry => entry.IsPrimary) ?? (candidate.Series.Count > 0 ? candidate.Series[0] : null);
        if (series is not null)
        {
            parts.Add(string.IsNullOrWhiteSpace(series.PositionLabel) ? series.Name : $"{series.Name} #{series.PositionLabel}");
        }

        if (!string.IsNullOrWhiteSpace(candidate.Language)) parts.Add(candidate.Language);
        return string.Join(" · ", parts);
    }

    private static string DescribeDetails(BookCandidate candidate)
    {
        var lines = new List<string> { $"{candidate.Title} by {string.Join(", ", candidate.Authors.Take(3))}" };
        var facts = DescribeCandidate(candidate);
        if (facts.Length > 0) lines.Add(facts);
        var publisher = new List<string>();
        if (!string.IsNullOrWhiteSpace(candidate.Publisher)) publisher.Add(candidate.Publisher);
        if (candidate.PageCount is > 0) publisher.Add($"{candidate.PageCount} pages");
        if (publisher.Count > 0) lines.Add(string.Join(", ", publisher));
        if (PlainText(candidate.Description) is { Length: > 0 } description) lines.Add(description);
        return string.Join("\n", lines);
    }

    /// <summary>Provider descriptions may carry markup. Chat shows plain text only, bounded.</summary>
    public static string PlainText(string? markup)
    {
        if (string.IsNullOrWhiteSpace(markup))
        {
            return string.Empty;
        }

        var text = TagPattern().Replace(markup, " ");
        text = System.Net.WebUtility.HtmlDecode(text);
        text = ConversationParser.Normalize(text);
        return text.Length <= MaxDescriptionLength ? text : text[..MaxDescriptionLength].TrimEnd() + "…";
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagPattern();
}
