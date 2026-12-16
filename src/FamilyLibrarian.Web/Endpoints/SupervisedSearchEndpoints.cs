using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// Supervised searches of one request (docs/04 §6). Administrator only, with anti-forgery protection on the one route
/// that searches: what these sources offer is never part of anything a requester can read or do.
/// </summary>
internal static class SupervisedSearchEndpoints
{
    internal static IEndpointRouteBuilder MapSupervisedSearchEndpoints(this IEndpointRouteBuilder app)
    {
        var supervised = app.MapGroup("/api/v1/admin/requests/{requestId:guid}")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        supervised.MapGet("/supervised-searches", GetAsync);
        supervised.MapPost("/formats/{formatId:guid}/supervised-searches", SearchNowAsync);
        supervised.MapPost("/formats/{formatId:guid}/supervised-searches/release", ReleaseHoldAsync);

        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid requestId, SupervisedSearchService service, ProviderBrowserLinks links, CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        return await service.GetOverviewAsync(requestId, cancellationToken) is { } overview
            ? Results.Ok(ToResponse(requestId, overview, links))
            : Results.NotFound();
    }

    private static async Task<IResult> SearchNowAsync(
        Guid requestId, Guid formatId, SupervisedSearchService service, ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        var outcome = await service.SearchNowAsync(requestId, formatId, cancellationToken);
        return outcome switch
        {
            SupervisedSearchNowOutcome.Searched => await GetAsync(requestId, service, links, cancellationToken),
            SupervisedSearchNowOutcome.NotFound => Results.NotFound(),
            SupervisedSearchNowOutcome.NotWanted => Results.Conflict(
                new { message = "That format is no longer waiting for a copy." }),
            _ => Results.Conflict(new { message = "No source is set up for supervised searches." })
        };
    }

    private static async Task<IResult> ReleaseHoldAsync(
        Guid requestId, Guid formatId, SupervisedSearchService service, ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        var outcome = await service.ReleaseHoldAsync(requestId, formatId, cancellationToken);
        return outcome switch
        {
            SupervisedSearchNowOutcome.Searched => await GetAsync(requestId, service, links, cancellationToken),
            SupervisedSearchNowOutcome.NotFound => Results.NotFound(),
            _ => Results.Conflict(new { message = "Nothing is holding that format back." })
        };
    }

    private static SupervisedSearchResponse ToResponse(
        Guid requestId, SupervisedSearchOverview overview, ProviderBrowserLinks links) => new(
        overview.Available,
        [.. overview.Formats.Select(format => new SupervisedFormatResponse(
            format.RequestFormatId,
            format.MediaType.ToString(),
            format.CanSearch,
            [.. format.Sources.Select(source => new SupervisedSourceResponse(
                source.ProviderId,
                source.ProviderName,
                source.CompletedAtUtc,
                links.Text(source.ProviderId, source.Error, ProviderBrowserLinks.WithheldText),
                source.NextAttemptAtUtc,
                source.CanRequest,
                [.. source.Candidates.Select(candidate => ToCandidate(requestId, format, source, candidate, links))]))],
            format.HeldForAdministrator))]);

    private static SupervisedCandidateResponse ToCandidate(
        Guid requestId, SupervisedFormatOverview format, SupervisedSourceOverview source,
        SupervisedCandidate candidate, ProviderBrowserLinks links)
    {
        var id = source.ProviderId;
        return new SupervisedCandidateResponse(
            candidate.ProviderResultId, links.Text(id, candidate.Title, "Source copy")!, links.Text(id, candidate.Author),
            links.Text(id, candidate.ReleaseName), links.Text(id, candidate.Format), links.Text(id, candidate.Language),
            candidate.SizeBytes, candidate.MatchBasis, links.Text(id, candidate.ReleaseConcern),
            links.Project(id, source.RegistrationId, candidate.ProviderResultId, candidate.InspectionUri,
                ProviderBrowserLinkEndpoints.SupervisedPath(requestId, format.RequestFormatId, source.RegistrationId,
                    candidate.ProviderResultId)),
            links.Text(id, candidate.SourceSummary), candidate.RequiresApproval,
            candidate.Availability ?? nameof(ProviderCandidateAvailability.Unknown),
            links.Text(id, candidate.Reason, ProviderBrowserLinks.WithheldText), candidate.CostState,
            links.Text(id, candidate.CostSummary, ProviderBrowserLinks.WithheldText), candidate.CostBytes,
            candidate.InspectionUri is not null && links.IsRestricted(id), candidate.CostObservedAtUtc,
            candidate.RequiresVip);
    }
}
