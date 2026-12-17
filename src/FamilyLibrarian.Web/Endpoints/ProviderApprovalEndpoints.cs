using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// Approving a provider's copy, and asking it to check again (docs/04 §8c). Administrator only, with anti-forgery
/// protection: nothing else, no background service, assistant or message reply, reaches these actions. The source's
/// own rules still apply to it; these checks govern this application's administrators.
/// </summary>
/// <remarks>
/// A source's own page for a copy (the offer's link) is not sent to the browser: opening such a page has to be limited
/// to trusted networks first, and until that exists no response carries the address.
/// </remarks>
internal static class ProviderApprovalEndpoints
{
    internal static IEndpointRouteBuilder MapProviderApprovalEndpoints(this IEndpointRouteBuilder app)
    {
        var approvals = app.MapGroup("/api/v1/admin/requests")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        approvals.MapGet("/{requestId:guid}/approvals", GetAsync);
        approvals.MapPost("/provider-interactions/{jobId:guid}/approve", ApproveAsync);
        approvals.MapPost("/provider-interactions/{jobId:guid}/check", CheckAsync);
        approvals.MapPost("/{requestId:guid}/approvals/{jobId:guid}/reconcile", ReconcileAsync);

        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid requestId, ProviderApprovalService service, ProviderBrowserLinks links, CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        return Results.Ok(ToResponse(requestId, await service.GetAsync(requestId, cancellationToken), links));
    }

    private static async Task<IResult> ApproveAsync(
        Guid jobId, ApproveProviderCopyRequest request, ProviderApprovalService service, ProviderBrowserLinks links,
        CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        return ToResult(await service.ApproveAsync(
            jobId, new ProviderApprovalRequest(request.OfferId, request.ActionId, request.Confirmed, request.Acknowledged),
            cancellationToken), links);
    }

    private static async Task<IResult> CheckAsync(
        Guid jobId, ProviderApprovalService service, ProviderBrowserLinks links, CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        return ToResult(await service.CheckAsync(jobId, cancellationToken), links);
    }

    private static IResult ToResult(ProviderApprovalCommandOutcome outcome, ProviderBrowserLinks links)
    {
        var body = new ProviderApprovalCommandResponse(
            outcome.Outcome.ToString(),
            links.Text(outcome.View?.ProviderId ?? string.Empty, outcome.Message, ProviderBrowserLinks.WithheldText),
            outcome.Code, outcome.RetryAfterSeconds,
            outcome.View is null ? null : ToResponse(outcome.View, links));
        return outcome.Outcome switch
        {
            ProviderApprovalOutcome.Applied or ProviderApprovalOutcome.Unknown => Results.Ok(body),
            ProviderApprovalOutcome.NotFound => Results.NotFound(),
            ProviderApprovalOutcome.ConfirmationRequired or ProviderApprovalOutcome.AcknowledgementRequired
                => Results.BadRequest(body),
            ProviderApprovalOutcome.ProviderUnavailable => Results.Json(body, statusCode: StatusCodes.Status502BadGateway),
            ProviderApprovalOutcome.Throttled => Results.Json(body, statusCode: StatusCodes.Status429TooManyRequests),
            _ => Results.Conflict(body)
        };
    }

    private static async Task<IResult> ReconcileAsync(
        Guid requestId, Guid jobId, AcquisitionJobPollingService polling, CancellationToken cancellationToken) =>
        await polling.ScheduleStagedRecoveryAsync(requestId, jobId, cancellationToken)
            ? Results.Accepted()
            : Results.Conflict(new { message = "This copy no longer needs recovery. Check its current status." });

    private static ProviderApprovalsResponse ToResponse(
        Guid requestId, ProviderApprovalSummary summary, ProviderBrowserLinks links) => new(
        [.. summary.Approvals.Select(view => ToResponse(view, links))],
        [.. summary.History.Select(record => new ProviderApprovalEventResponse(
            record.ProviderAcquisitionJobId, record.OccurredAtUtc, record.Type, record.Origin, record.ActionId,
            record.AllowsCost, record.Acknowledged, links.Text(record.ProviderId, record.ShownCostSummary),
            [.. record.Warnings.Select(warning => links.Text(record.ProviderId, warning, ProviderBrowserLinks.WithheldText)!)],
            links.Text(record.ProviderId, record.ObservedCostSummary), links.Text(record.ProviderId, record.Message)))],
        [.. summary.Copies.Select(copy => ToResponse(requestId, copy, links))]);

    private static ProviderCopyResponse ToResponse(Guid requestId, ProviderCopyView copy, ProviderBrowserLinks links)
    {
        string? Text(string? value) => links.Text(copy.ProviderId, value, ProviderBrowserLinks.WithheldText);
        return new(
            copy.JobId, copy.RequestFormatId, copy.MediaType.ToString(), copy.ProviderId, copy.ProviderName,
            copy.CandidateReference,
            copy.Release is { } release
                ? new ProviderCopyReleaseResponse(
                    Text(release.Title), Text(release.Author), Text(release.ReleaseName), Text(release.Format),
                    Text(release.Language), release.SizeBytes, Text(release.SourceSummary), Text(release.ReleaseConcern),
                    release.Availability, Text(release.PolicyReason), release.CostState, Text(release.CostSummary),
                    release.CostBytes, release.ObservedAtUtc, release.CostObservedAtUtc)
                : null,
            copy.Stage.Stage, copy.Stage.ChipStatus, copy.Stage.ProgressCode, copy.Stage.Label, Text(copy.Stage.Explanation)!,
            copy.Stage.Alternatives.ToString(), copy.Stage.CanCancel, copy.Stage.CanRetryWithdrawal,
            copy.ProgressPercent, copy.BytesCompleted, copy.BytesTotal, copy.ApprovedAtUtc, copy.LastCheckedAtUtc,
            copy.NextCheckAtUtc, Text(copy.ObservedCost), copy.ObservedCostAtUtc, copy.Stage.DeliveryUri?.ToString(),
            Text(copy.HoldMessage), copy.HoldSinceUtc, copy.WithdrawalTriedAtUtc, copy.Stage.CanReconcile,
            links.Project(copy.ProviderId, copy.ExternalProviderId, copy.CandidateReference, copy.InspectionUri,
                ProviderBrowserLinkEndpoints.SupervisedPath(requestId, copy.RequestFormatId, copy.ExternalProviderId,
                    copy.CandidateReference)),
            copy.InspectionUri is not null && links.IsRestricted(copy.ProviderId));
    }

    private static ProviderApprovalResponse ToResponse(ProviderApprovalView view, ProviderBrowserLinks links)
    {
        string? Text(string? value) => links.Text(view.ProviderId, value, ProviderBrowserLinks.WithheldText);
        return new(
            view.JobId, view.RequestFormatId, view.ProviderName, view.Phase, Text(view.Message), view.Offer?.OfferId,
            Text(view.Offer?.Confirmation),
            [.. (view.Offer?.Actions ?? []).Select(action => new ProviderApprovalActionResponse(
                action.Id, Text(action.Label)!, action.AllowsCost, action.Cost?.State.ToString(), Text(action.Cost?.Summary),
                [.. action.Warnings.Select(warning => Text(warning)!)], Text(action.Acknowledgement),
                action.MaxCostBytes, action.Acknowledges is not null))],
            view.NextCheckAtUtc,
            view.Check is { } check ? new ProviderApprovalCheckResponse(check.Available, check.AvailableAtUtc, check.Remaining) : null,
            view.Authorization is { } authorization
                ? new ProviderApprovalAuthorizationResponse(
                    authorization.State.ToString(), authorization.ActionId, authorization.AllowsCost,
                    authorization.ApprovedAtUtc, authorization.ExpiresAtUtc, authorization.Profile.ToString(),
                    authorization.MaxCostBytes)
                : null,
            view.CanApprove, Text(view.CannotApproveReason), view.Unreachable, Text(view.WithheldReason));
    }
}
