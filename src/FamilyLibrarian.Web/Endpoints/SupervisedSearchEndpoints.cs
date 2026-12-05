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

        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid requestId, SupervisedSearchService service, CancellationToken cancellationToken) =>
        await service.GetOverviewAsync(requestId, cancellationToken) is { } overview
            ? Results.Ok(ToResponse(overview))
            : Results.NotFound();

    private static async Task<IResult> SearchNowAsync(
        Guid requestId, Guid formatId, SupervisedSearchService service, CancellationToken cancellationToken) =>
        await service.SearchNowAsync(requestId, formatId, cancellationToken) switch
        {
            SupervisedSearchNowOutcome.Searched =>
                Results.Ok(ToResponse((await service.GetOverviewAsync(requestId, cancellationToken))!)),
            SupervisedSearchNowOutcome.NotFound => Results.NotFound(),
            SupervisedSearchNowOutcome.NotWanted => Results.Conflict(
                new { message = "That format is no longer waiting for a copy." }),
            _ => Results.Conflict(new { message = "No source is set up for supervised searches." })
        };

    private static SupervisedSearchResponse ToResponse(SupervisedSearchOverview overview) => new(
        overview.Available,
        [.. overview.Formats.Select(format => new SupervisedFormatResponse(
            format.RequestFormatId,
            format.MediaType.ToString(),
            format.CanSearch,
            [.. format.Sources.Select(source => new SupervisedSourceResponse(
                source.ProviderId,
                source.ProviderName,
                source.CompletedAtUtc,
                source.Error,
                source.NextAttemptAtUtc,
                source.CanRequest,
                [.. source.Candidates.Select(candidate => new SupervisedCandidateResponse(
                    candidate.ProviderResultId, candidate.Title, candidate.Author, candidate.ReleaseName,
                    candidate.Format, candidate.Language, candidate.SizeBytes, candidate.MatchBasis,
                    candidate.ReleaseConcern, candidate.InspectionUri, candidate.SourceSummary,
                    candidate.RequiresApproval,
                    // A search stored before availability was kept has none: that is unknown, never blocked or allowed.
                    candidate.Availability ?? nameof(ProviderCandidateAvailability.Unknown), candidate.Reason, candidate.CostState,
                    candidate.CostSummary, candidate.CostBytes))]))]))]);
}
