using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Providers;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// A source's account information (docs/04 §8d). Administrator only, and read only: there is nothing here to send.
/// </summary>
internal static class ProviderAccountEndpoints
{
    internal static IEndpointRouteBuilder MapProviderAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var accounts = app.MapGroup("/api/v1/admin")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        accounts.MapGet("/external-providers/{id:guid}/accounts", GetForProviderAsync);
        accounts.MapGet("/requests/provider-interactions/{jobId:guid}/account", GetForJobAsync);

        return app;
    }

    private static async Task<IResult> GetForProviderAsync(
        Guid id, ProviderAccountService service, CancellationToken cancellationToken) =>
        await service.GetAsync(id, cancellationToken) is { } view
            ? Results.Ok(new ProviderAccountsResponse(
                view.State.ToString(),
                [.. (view.List?.Accounts ?? []).Select(ToResponse)],
                view.List?.NotShown ?? 0,
                view.List?.CountVerified ?? true))
            : Results.NotFound();

    private static async Task<IResult> GetForJobAsync(
        Guid jobId, ProviderAccountService service, CancellationToken cancellationToken) =>
        await service.GetForJobAsync(jobId, cancellationToken) is { } match
            ? Results.Ok(new ProviderCopyAccountResponse(
                match.State.ToString(), match.Account is null ? null : ToResponse(match.Account)))
            : Results.NotFound();

    private static ProviderAccountResponse ToResponse(ProviderAccount account) => new(
        account.AccountId, account.Label, account.Sources, account.SourcesNotShown, account.SourcesVerified,
        new ProviderAccountObservationResponse(
            account.Observation.State.ToString(), account.Observation.ObservedAtUtc, account.Observation.LastAttemptAtUtc,
            account.Observation.NextRefreshAtUtc, account.Observation.LastErrorCode,
            account.Observation.StaleAfterSeconds, account.Observation.Provenance),
        account.Facts is { } facts
            ? new ProviderAccountFactsResponse(
                facts.UploadedBytes, facts.DownloadedBytes, facts.Ratio, facts.RatioUnbounded, facts.BonusPoints,
                facts.FreeDownloadAllowances, facts.OpenObligations, facts.ObligationLimit, facts.Connectable,
                facts.SessionValid,
                facts.Warnings?.Select(warning => new ProviderAccountWarningResponse(warning.Code, warning.Message)).ToArray(),
                facts.WarningsNotShown, facts.WarningsVerified,
                facts.ObligationsObservedAtUtc,
                facts.Vip is { } vip ? new ProviderAccountVipResponse(vip.Active, vip.UntilUtc) : null)
            : null,
        account.Capacity is { } capacity
            ? new ProviderAccountCapacityResponse(
                capacity.PendingApprovals, capacity.PendingApprovalLimit, capacity.UncertainSubmissions,
                capacity.ObservedAtUtc)
            : null);
}
