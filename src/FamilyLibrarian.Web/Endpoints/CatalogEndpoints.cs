using System.Text.Json;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Policy;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Contracts.Catalog;
using FamilyLibrarian.Contracts.Policy;
using FamilyLibrarian.Domain;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Providers;
using FamilyLibrarian.Web.Logging;
using FamilyLibrarian.Web.Catalog;

namespace FamilyLibrarian.Web.Endpoints;

internal static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        // The catalog stopped being an anonymous development surface when requests
        // arrived: a request needs a server-verified owner, and searching now sends
        // family search terms to third-party providers on an identified user's behalf.
        var catalog = app.MapGroup("/api/v1/catalog")
            .RequireAuthorization()
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        catalog.MapGet("/search", SearchCatalogAsync);
        catalog.MapPost("/search/runs", StartCatalogSearchRunAsync);
        catalog.MapGet("/search/runs/{runId:guid}", GetCatalogSearchRunAsync);
        catalog.MapDelete("/search/runs/{runId:guid}", CancelCatalogSearchRunAsync);
        catalog.MapGet("/candidates/{providerId}/{externalId}", GetCatalogCandidateAsync);
        catalog.MapPost("/candidates/{providerId}/{externalId}/resolve", ResolveCatalogCandidateAsync);
        catalog.MapGet("/request-formats", GetRequestFormatsAsync);
        catalog.MapGet("/works/{workId:guid}", GetCatalogWorkAsync);
        catalog.MapGet("/works/{workId:guid}/fulfillment-options", GetWorkFulfillmentOptionsAsync);
        catalog.MapGet("/works/{workId:guid}/library-copies", GetWorkLibraryCopiesAsync);
        catalog.MapPost("/availability", GetCandidateAvailabilityAsync);
        catalog.MapPost("/availability/library", GetCandidateLibraryCopiesAsync);
        catalog.MapPost("/availability/runs", StartCandidateAvailabilityRunAsync);
        catalog.MapGet("/availability/runs/{runId:guid}", GetCandidateAvailabilityRunAsync);
        catalog.MapDelete("/availability/runs/{runId:guid}", CancelCandidateAvailabilityRunAsync);
        catalog.MapGet("/external-library-links", GetExternalLibraryLinksAsync);
    }

    private static async Task<IResult> SearchCatalogAsync(
        string? q,
        int? page,
        ICatalogSearchService search,
        ICurrentUser currentUser,
        CatalogBrowseNavigation navigation,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var searchText = q?.Trim();
        if (!CatalogSearchLimits.IsValidQueryText(searchText))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["q"] = ["Enter between 2 and 200 characters to search the catalog."]
            });
        }

        var searchPage = page ?? 1;
        if (!CatalogSearchLimits.IsValidPage(searchPage))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["page"] = [$"Enter a page between 1 and {BookSearchQuery.MaximumPage}."]
            });
        }

        var query = new BookSearchQuery(searchText!, searchPage);
        var logger = loggerFactory.CreateLogger("FamilyLibrarian.MetadataSearch");
        var outcome = await search.SearchAsync(query, cancellationToken);
        LogProviderFailures(logger, outcome.ProviderResults);

        var response = ToResponse(outcome, searchText!);
        return Results.Ok(currentUser.UserId is { } userId
            ? navigation.Attach(userId, CatalogBrowseNavigation.LegacySearchScope(searchText!, searchPage), outcome, response)
            : response);
    }

    private static async Task<IResult> GetCatalogCandidateAsync(
        string providerId,
        string externalId,
        IActiveMetadataProviderResolver providerResolver,
        ICurrentUser currentUser,
        CatalogBrowseNavigation navigation,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        // Resolving through the active set means a disabled provider cannot be
        // reached by addressing its id directly.
        var provider = await providerResolver.FindActiveProviderAsync(providerId, cancellationToken);
        if (provider is null)
        {
            return Results.NotFound();
        }

        try
        {
            var candidate = await provider.GetDetailsAsync(externalId, cancellationToken);
            if (candidate is null) return Results.NotFound();
            // Navigation comes from this one already-fetched record; it never triggers another provider call.
            var response = ToResponse(candidate);
            return Results.Ok(currentUser.UserId is { } userId
                ? response with { Navigation = navigation.ForDetail(userId, candidate) }
                : response);
        }
        catch (HttpRequestException exception)
        {
            LogProviderFailure(loggerFactory, provider, exception);
            return Results.Problem(
                title: "Catalog provider unavailable",
                detail: "The selected catalog source is temporarily unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (JsonException exception)
        {
            LogProviderFailure(loggerFactory, provider, exception);
            return Results.Problem(
                title: "Catalog provider unavailable",
                detail: "The selected catalog source returned an invalid response.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogProviderFailure(loggerFactory, provider, exception);
            return Results.Problem(
                title: "Catalog provider unavailable",
                detail: "The selected catalog source timed out.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> ResolveCatalogCandidateAsync(
        string providerId,
        string externalId,
        CatalogWorkResolver resolver,
        HttpContext httpContext,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await resolver.ResolveAsync(providerId, externalId, cancellationToken);
            var response = await ToWorkResponseAsync(result.Work, resolver, cancellationToken);
            return result.WasCreated
                ? Results.Created($"/api/v1/catalog/works/{result.Work.Id}", response)
                : Results.Ok(response);
        }
        catch (CatalogResolutionException exception)
        {
            return ToResolutionProblem(exception.Fault, httpContext);
        }
        catch (ArgumentException)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["providerReference"] = ["The provider reference is invalid."]
            });
        }
        catch (HttpRequestException exception)
        {
            MetadataProviderLog.CandidateDetailsUnavailable(
                loggerFactory.CreateLogger("FamilyLibrarian.MetadataSearch"),
                providerId,
                exception);
            return Results.Problem(
                title: "Catalog provider unavailable",
                detail: "The selected catalog source is temporarily unavailable.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (JsonException exception)
        {
            MetadataProviderLog.CandidateDetailsUnavailable(
                loggerFactory.CreateLogger("FamilyLibrarian.MetadataSearch"),
                providerId,
                exception);
            return Results.Problem(
                title: "Catalog provider unavailable",
                detail: "The selected catalog source returned an invalid response.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            MetadataProviderLog.CandidateDetailsUnavailable(
                loggerFactory.CreateLogger("FamilyLibrarian.MetadataSearch"),
                providerId,
                exception);
            return Results.Problem(
                title: "Catalog provider unavailable",
                detail: "The selected catalog source timed out.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>
    /// Every expected resolution failure becomes a deliberate status with a safe machine-readable <c>code</c>; no entity, SQL or
    /// provider payload is exposed. Busy/unavailable/unconfirmed outcomes are retryable and say so.
    /// </summary>
    private static IResult ToResolutionProblem(CatalogResolutionFault fault, HttpContext httpContext)
    {
        var (status, title, detail, code, retryable) = fault switch
        {
            CatalogResolutionFault.UnknownProvider => (StatusCodes.Status404NotFound, "Catalog source not found",
                "The selected catalog source is not installed.", "catalog.provider_unknown", false),
            CatalogResolutionFault.CandidateNotFound => (StatusCodes.Status404NotFound, "Catalog record not found",
                "The selected catalog source has no such record.", "catalog.candidate_not_found", false),
            CatalogResolutionFault.ProviderNotEnabled => (StatusCodes.Status409Conflict, "Catalog source not enabled",
                "The selected catalog source is switched off, so it was not asked.", "catalog.provider_not_enabled", false),
            CatalogResolutionFault.Conflict => (StatusCodes.Status409Conflict, "Catalog changed at the same time",
                "The catalog changed at the same time and nothing was added. Try again.", "catalog.conflict", false),
            CatalogResolutionFault.Busy => (StatusCodes.Status503ServiceUnavailable, "Catalog busy",
                "The catalog is busy with another change. Try again shortly.", "catalog.busy", true),
            CatalogResolutionFault.OutcomeUnknown => (StatusCodes.Status503ServiceUnavailable, "Catalog change not confirmed",
                "The result of the catalog change could not be confirmed. Check before trying again.", "catalog.outcome_unknown", true),
            _ => (StatusCodes.Status503ServiceUnavailable, "Catalog unavailable",
                "The catalog is temporarily unavailable. Try again shortly.", "catalog.unavailable", true)
        };

        if (retryable)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds;
        }

        return Results.Problem(
            title: title,
            detail: detail,
            statusCode: status,
            extensions: new Dictionary<string, object?> { ["code"] = code });
    }

    private const string RetryAfterSeconds = "5";

    private static async Task<IResult> GetCatalogWorkAsync(
        Guid workId,
        CatalogWorkResolver resolver,
        CancellationToken cancellationToken)
    {
        var work = await resolver.GetWorkAsync(workId, cancellationToken);
        return work is null
            ? Results.NotFound()
            : Results.Ok(await ToWorkResponseAsync(work, resolver, cancellationToken));
    }

    private static async Task<IResult> GetWorkFulfillmentOptionsAsync(
        Guid workId,
        HttpContext context,
        IWorkFulfillmentOptionsService fulfillment,
        AcquisitionPolicyService policyService,
        IPolicyRanker ranker,
        IFormatReadinessService readiness,
        CancellationToken cancellationToken)
    {
        var ebook = await fulfillment.GetOptionsAsync(workId, RequestMediaType.Ebook, cancellationToken);
        var audiobook = await fulfillment.GetOptionsAsync(workId, RequestMediaType.Audiobook, cancellationToken);
        var profileId = await policyService.GetEffectiveProfileIdAsync(cancellationToken);

        var ebookReadiness = await readiness.CheckAsync(RequestMediaType.Ebook, cancellationToken);
        var audiobookReadiness = await readiness.CheckAsync(RequestMediaType.Audiobook, cancellationToken);
        var isAdmin = context.User.IsInRole(RoleNames.Admin);
        context.Response.Headers.CacheControl = "no-store";

        return Results.Ok(new WorkFulfillmentOptionsResponse(
            ebook.Select(option => ProjectFulfillmentOption(option, isAdmin)).ToArray(),
            audiobook.Select(option => ProjectFulfillmentOption(option, isAdmin)).ToArray(),
            ToRecommendationResponse(ranker.Recommend(ebook, profileId)),
            ToRecommendationResponse(ranker.Recommend(audiobook, profileId)),
            ToFormatReadinessResponse(ebookReadiness),
            ToFormatReadinessResponse(audiobookReadiness),
            ebook is UnansweredSourceOptions || audiobook is UnansweredSourceOptions));
    }

    /// <summary>
    /// What the household's own libraries already hold for a Work. Separate from the fulfillment options so a book page
    /// can show an existing copy without waiting on, or contacting, any acquisition source.
    /// </summary>
    private static async Task<IResult> GetWorkLibraryCopiesAsync(
        Guid workId,
        IWorkFulfillmentOptionsService fulfillment,
        CancellationToken cancellationToken)
    {
        var ebook = await fulfillment.GetOwnedOptionsAsync(workId, RequestMediaType.Ebook, cancellationToken);
        var audiobook = await fulfillment.GetOwnedOptionsAsync(workId, RequestMediaType.Audiobook, cancellationToken);

        return Results.Ok(new CandidateAvailabilityResponse(
            ebook.Select(ToFulfillmentOptionResponse).ToArray(),
            audiobook.Select(ToFulfillmentOptionResponse).ToArray()));
    }

    /// <summary>
    /// The search-result-badge counterpart to <see cref="GetWorkFulfillmentOptionsAsync"/> --
    /// checks a raw catalog candidate's title/authors/ISBNs directly, without
    /// requiring it to be resolved into a persisted Work first.
    /// </summary>
    private static Task<IResult> GetCandidateAvailabilityAsync(
        CandidateAvailabilityRequest request,
        ICandidateAvailabilityService availability,
        CancellationToken cancellationToken) =>
        CheckCandidateAsync(request, availability, RequestedScope(request), cancellationToken);

    private static Task<IResult> GetCandidateLibraryCopiesAsync(
        CandidateAvailabilityRequest request,
        ICandidateAvailabilityService availability,
        CancellationToken cancellationToken) =>
        CheckCandidateAsync(request, availability, AvailabilityScope.LibraryOnly, cancellationToken);

    private static AvailabilityScope RequestedScope(CandidateAvailabilityRequest request) =>
        request.LibraryAlreadyChecked ? AvailabilityScope.SourcesOnly : AvailabilityScope.LibraryFirst;

    private static async Task<IResult> CheckCandidateAsync(
        CandidateAvailabilityRequest request,
        ICandidateAvailabilityService availability,
        AvailabilityScope scope,
        CancellationToken cancellationToken)
    {
        var title = request.Title?.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["title"] = ["A title is required to check availability."]
            });
        }

        var identity = new BookIdentity(
            title,
            request.Authors.Count > 0 ? request.Authors[0] : null,
            request.Isbn13s);
        var result = await availability.GetAvailabilityAsync(identity, cancellationToken, scope);

        return Results.Ok(new CandidateAvailabilityResponse(
            result.Ebook.Select(ToFulfillmentOptionResponse).ToArray(),
            result.Audiobook.Select(ToFulfillmentOptionResponse).ToArray()));
    }

    private static IResult StartCatalogSearchRunAsync(
        CatalogSearchRequest request,
        ICurrentUser currentUser,
        CatalogSearchRunCoordinator coordinator)
    {
        var searchText = request.Query?.Trim();
        if (!CatalogSearchLimits.IsValidQueryText(searchText) || !CatalogSearchLimits.IsValidPage(request.Page))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["query"] = ["Enter a query of 2–200 characters and a valid page number."] });
        if (currentUser.UserId is not { } userId) return Results.Unauthorized();
        if (request.PreviousRunId is { } previousId &&
            (!coordinator.TryGet(userId, previousId, out var previous) || previous is null || !previous.IsComplete ||
             previous.Query.Text != searchText || previous.Query.Page + 1 != request.Page))
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Search expired", detail: "Search again to load more results.");
        var run = coordinator.Start(userId, new BookSearchQuery(searchText!, request.Page), request.PreviousRunId);
        return run is null ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) :
            Results.Accepted($"/api/v1/catalog/search/runs/{run.Id}", new CatalogSearchRunStartedResponse(run.Id));
    }

    private static IResult GetCatalogSearchRunAsync(
        Guid runId,
        string? q,
        ICurrentUser currentUser,
        CatalogSearchRunCoordinator coordinator,
        ICatalogSearchService search,
        CatalogBrowseNavigation navigation)
    {
        if (currentUser.UserId is not { } userId || !coordinator.TryGet(userId, runId, out var run) || run is null)
            return Results.NotFound();
        var (isComplete, results) = run.Read();
        var snapshot = results
            .Select(result => new ProviderSearchResult(result.ProviderId, result.ProviderName, result.Succeeded, result.Candidates, result.HasMore))
            .ToArray();
        var outcome = search.Compose(snapshot, run.Query);
        // The context is keyed by (owner, run) so polling reuses one; it holds copies, so it outlives the run.
        var response = navigation.Attach(userId, CatalogBrowseNavigation.RunScope(run.Id), outcome, ToResponse(outcome, run.Query.Text));
        return Results.Ok(new CatalogSearchRunResponse(response, isComplete));
    }

    private static IResult CancelCatalogSearchRunAsync(Guid runId, ICurrentUser currentUser, CatalogSearchRunCoordinator coordinator) =>
        currentUser.UserId is { } userId && coordinator.Cancel(userId, runId) ? Results.NoContent() : Results.NotFound();

    private static IResult StartCandidateAvailabilityRunAsync(
        CandidateAvailabilityRequest request,
        ICurrentUser currentUser,
        AvailabilityRunCoordinator coordinator)
    {
        var title = request.Title?.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["title"] = ["A title is required to check availability."]
            });
        }

        if (currentUser.UserId is not { } userId)
        {
            return Results.Unauthorized();
        }

        var run = coordinator.Start(userId, new BookIdentity(
            title, request.Authors.Count > 0 ? request.Authors[0] : null, request.Isbn13s), RequestedScope(request));
        return run is null
            ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
            : Results.Accepted($"/api/v1/catalog/availability/runs/{run.Id}", new CandidateAvailabilityRunStartedResponse(run.Id));
    }

    private static IResult GetCandidateAvailabilityRunAsync(
        Guid runId,
        ICurrentUser currentUser,
        AvailabilityRunCoordinator coordinator)
    {
        if (currentUser.UserId is not { } userId || !coordinator.TryGet(userId, runId, out var run) || run is null)
        {
            return Results.NotFound();
        }

        var (isComplete, options) = run.Read();
        var facts = options
            .GroupBy(option => (option.OptionKind.ToString(), MediaType: option.MediaType.ToString()))
            .Select(group => new AvailabilityFactResponse(
                group.Key.Item1, group.Key.MediaType, group.Any(option => option.IsPublicDomain)))
            .ToArray();
        return Results.Ok(new CandidateAvailabilityRunResponse(isComplete, facts));
    }

    private static IResult CancelCandidateAvailabilityRunAsync(
        Guid runId,
        ICurrentUser currentUser,
        AvailabilityRunCoordinator coordinator) =>
        currentUser.UserId is { } userId && coordinator.Cancel(userId, runId)
            ? Results.NoContent()
            : Results.NotFound();

    private static async Task<IResult> GetExternalLibraryLinksAsync(
        ICwaSettingsStore cwaSettingsStore,
        IAudiobookshelfSettingsStore audiobookshelfSettingsStore,
        CancellationToken cancellationToken)
    {
        var cwa = await cwaSettingsStore.FindAsync(cancellationToken);
        var audiobookshelf = await audiobookshelfSettingsStore.FindAsync(cancellationToken);

        // PublicUrl, when set, is what a family member's browser can actually
        // reach -- OpdsBaseUrl/BaseUrl are only guaranteed reachable by Family
        // Librarian's own backend (in a containerized deployment they are
        // routinely a Docker-internal hostname like http://cwa:8083).
        var cwaLinkUrl = cwa is not null ? cwa.PublicUrl ?? cwa.OpdsBaseUrl : null;
        var cwaUrl = cwa is not null && cwa.IsEnabled && !string.IsNullOrWhiteSpace(cwaLinkUrl)
            ? cwaLinkUrl
            : null;
        var audiobookshelfLinkUrl = audiobookshelf is not null ? audiobookshelf.PublicUrl ?? audiobookshelf.BaseUrl : null;
        var audiobookshelfUrl = audiobookshelf is not null && audiobookshelf.IsEnabled && !string.IsNullOrWhiteSpace(audiobookshelfLinkUrl)
            ? audiobookshelfLinkUrl
            : null;

        return Results.Ok(new ExternalLibraryLinksResponse(cwaUrl, audiobookshelfUrl));
    }

    private static FormatReadinessResponse ToFormatReadinessResponse(FormatReadiness readiness) =>
        new(readiness.IsReady, readiness.Reason, readiness.IsEnabled);

    private static async Task<IResult> GetRequestFormatsAsync(
        IFormatReadinessService readiness,
        CancellationToken cancellationToken) =>
        Results.Ok(new RequestFormatsResponse(
            ToFormatReadinessResponse(await readiness.CheckAsync(RequestMediaType.Ebook, cancellationToken)),
            ToFormatReadinessResponse(await readiness.CheckAsync(RequestMediaType.Audiobook, cancellationToken))));

    private static FulfillmentOptionResponse ToFulfillmentOptionResponse(FulfillmentOption option) => new(
        option.ProviderId,
        option.ProviderResultId,
        option.OptionKind.ToString(),
        option.AcquisitionMethod.ToString(),
        option.ExternalActionUri?.ToString(),
        option.MatchBasis?.ToString(),
        option.RequiresLanguageConfirmation,
        option.IsPublicDomain,
        option.ReaderUri?.ToString());

    private static FulfillmentOptionResponse ProjectFulfillmentOption(FulfillmentOption option, bool isAdmin)
    {
        var response = ToFulfillmentOptionResponse(option);
        if (!isAdmin || option.OptionKind != OptionKind.DirectAcquisition ||
            option.ProviderId is not (ProviderRegistry.GutenbergProviderId or ProviderRegistry.LibriVoxProviderId))
        {
            return response;
        }

        return response with
        {
            CandidateTitle = option.Title,
            CandidateFormat = option.Format,
            Narrator = option.Narrator,
            AdminInspectionUri = option.AdminInspectionUri?.AbsoluteUri
        };
    }

    private static RecommendationResponse? ToRecommendationResponse(FulfillmentRecommendation? recommendation) =>
        recommendation is null
            ? null
            : new RecommendationResponse(
                recommendation.Option.ProviderId,
                recommendation.Option.ProviderResultId,
                recommendation.ProfileId,
                recommendation.Reason);

    private static void LogProviderFailures(ILogger logger, IReadOnlyList<ProviderSearchResult> providerResults)
    {
        foreach (var result in providerResults.Where(result => result.Failure is not null))
        {
            var failure = result.Failure!;
            switch (failure.Kind)
            {
                case ProviderSearchFailureKind.Unavailable:
                    MetadataProviderLog.SearchUnavailable(logger, result.ProviderId, failure.Exception);
                    break;
                case ProviderSearchFailureKind.InvalidResponse:
                    MetadataProviderLog.SearchReturnedInvalidJson(logger, result.ProviderId, failure.Exception);
                    break;
                case ProviderSearchFailureKind.TimedOut:
                    MetadataProviderLog.SearchTimedOut(logger, result.ProviderId, failure.Exception);
                    break;
            }
        }
    }

    private static CatalogSearchResponse ToResponse(CatalogSearchOutcome outcome, string searchText) => new(
        outcome.Candidates.Select(candidate => ToResponse(candidate, searchText)).ToArray(),
        outcome.Providers
            .Select(provider => new CatalogProviderSearchStatusResponse(provider.ProviderId, provider.ProviderName, provider.Succeeded))
            .ToArray(),
        outcome.Page,
        outcome.HasMore);

    private static void LogProviderFailure(
        ILoggerFactory loggerFactory,
        IBookMetadataProvider provider,
        Exception exception) =>
        MetadataProviderLog.CandidateDetailsUnavailable(
            loggerFactory.CreateLogger("FamilyLibrarian.MetadataSearch"),
            provider.Id,
            exception);

    private static CatalogBookCandidateResponse ToResponse(BookCandidate candidate) =>
        ToResponse(candidate, string.Empty);

    private static CatalogBookCandidateResponse ToResponse(
        BookCandidate candidate,
        string searchText) => new(
        candidate.ProviderId,
        candidate.ProviderName,
        candidate.ExternalId,
        BookCandidateVersion.Assess(candidate).Kind == "Collection" ? candidate.WorkTitle ?? candidate.Title : candidate.Title,
        candidate.Authors,
        candidate.Description,
        candidate.CoverUrl,
        candidate.PublicationDate,
        candidate.Editions.Select(edition => new CatalogEditionResponse(
            edition.Title,
            edition.Isbn13,
            edition.Format,
            edition.PublicationDate, edition.Language, edition.Publisher)).ToArray(),
        candidate.Series.Select(series => new CatalogSeriesResponse(
            series.Name,
            series.PositionLabel,
            series.IsPrimary)).ToArray(),
        candidate.Publisher,
        candidate.PageCount,
        candidate.Subjects,
        candidate.SourceUrl,
        BookCandidateGrouper.GetMatchKind(candidate, searchText).ToString(),
        candidate.MergedSources.Select(source => new CatalogCandidateSourceResponse(
            source.ProviderId,
            source.ProviderName,
            source.ExternalId,
            source.SourceUrl)).ToArray(),
        candidate.Language,
        BookCandidateVersion.Assess(candidate).Kind,
        BookCandidateVersion.Assess(candidate).Label,
        BookCandidateVersion.Assess(candidate).Explanation)
    {
        PublicationDatePrecision = candidate.PublicationDatePrecision?.ToString(),
        PublicationDateBasis = candidate.PublicationDateBasis?.ToString()
    };

    private static async Task<CatalogWorkResponse> ToWorkResponseAsync(
        Domain.Catalog.Work work,
        CatalogWorkResolver resolver,
        CancellationToken cancellationToken)
    {
        var sources = await resolver.GetWorkSourcesAsync(work.Id, cancellationToken);
        return new CatalogWorkResponse(
            work.Id,
            work.CanonicalTitle,
            work.Authors
                .OrderBy(author => author.Ordinal)
                .Select(author => new CatalogWorkAuthorResponse(author.Author.Id, author.Author.CanonicalName))
                .ToArray(),
            work.Description,
            work.CoverUrl,
            work.FirstPublicationDate,
            work.Editions
                .OrderBy(edition => edition.PublicationDate)
                .ThenBy(edition => edition.Title, StringComparer.Ordinal)
                .Select(edition => new CatalogEditionResponse(
                    edition.Title,
                    edition.Isbn13,
                    edition.Format.ToString(),
                    edition.PublicationDate))
                .ToArray(),
            work.SeriesEntries
                .OrderByDescending(entry => entry.IsPrimary)
                .ThenBy(entry => entry.PositionSort)
                .ThenBy(entry => entry.PositionLabel, StringComparer.Ordinal)
                .Select(entry => new CatalogSeriesResponse(
                    entry.Series.Name,
                    entry.PositionLabel,
                    entry.IsPrimary,
                    entry.SeriesId,
                    entry.PositionState?.ToString()))
                .ToArray(),
            sources.Select(source => new CatalogWorkSourceResponse(
                source.ProviderId,
                source.ExternalId,
                source.ObservedAtUtc)).ToArray())
        {
            PublicationDatePrecision = work.FirstPublicationPrecision?.ToString(),
            PublicationDateBasis = work.FirstPublicationBasis?.ToString()
        };
    }

}
