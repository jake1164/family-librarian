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

        return app;
    }

    private static async Task<IResult> GetAsync(
        Guid requestId, ProviderApprovalService service, CancellationToken cancellationToken) =>
        Results.Ok(ToResponse(await service.GetAsync(requestId, cancellationToken)));

    private static async Task<IResult> ApproveAsync(
        Guid jobId, ApproveProviderCopyRequest request, ProviderApprovalService service, CancellationToken cancellationToken) =>
        ToResult(await service.ApproveAsync(
            jobId, new ProviderApprovalRequest(request.OfferId, request.ActionId, request.Confirmed, request.Acknowledged),
            cancellationToken));

    private static async Task<IResult> CheckAsync(
        Guid jobId, ProviderApprovalService service, CancellationToken cancellationToken) =>
        ToResult(await service.CheckAsync(jobId, cancellationToken));

    private static IResult ToResult(ProviderApprovalCommandOutcome outcome)
    {
        var body = new ProviderApprovalCommandResponse(
            outcome.Outcome.ToString(), outcome.Message, outcome.Code, outcome.RetryAfterSeconds,
            outcome.View is null ? null : ToResponse(outcome.View));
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

    private static ProviderApprovalsResponse ToResponse(ProviderApprovalSummary summary) => new(
        [.. summary.Approvals.Select(ToResponse)],
        [.. summary.History.Select(record => new ProviderApprovalEventResponse(
            record.ProviderAcquisitionJobId, record.OccurredAtUtc, record.Type, record.Origin, record.ActionId,
            record.AllowsCost, record.Acknowledged, record.ShownCostSummary, record.Warnings,
            record.ObservedCostSummary, record.Message))],
        [.. summary.Copies.Select(ToResponse)]);

    private static ProviderCopyResponse ToResponse(ProviderCopyView copy) => new(
        copy.JobId, copy.RequestFormatId, copy.MediaType.ToString(), copy.ProviderId, copy.ProviderName,
        copy.CandidateReference,
        copy.Release is { } release
            ? new ProviderCopyReleaseResponse(
                release.Title, release.Author, release.ReleaseName, release.Format, release.Language, release.SizeBytes,
                release.SourceSummary, release.ReleaseConcern, release.Availability, release.PolicyReason,
                release.CostState, release.CostSummary, release.CostBytes, release.ObservedAtUtc)
            : null,
        copy.Stage.Stage, copy.Stage.ChipStatus, copy.Stage.ProgressCode, copy.Stage.Label, copy.Stage.Explanation,
        copy.Stage.Alternatives.ToString(), copy.Stage.CanCancel, copy.Stage.CanRetryWithdrawal,
        copy.ProgressPercent, copy.BytesCompleted, copy.BytesTotal, copy.ApprovedAtUtc, copy.LastCheckedAtUtc,
        copy.NextCheckAtUtc, copy.ObservedCost, copy.ObservedCostAtUtc, copy.Stage.DeliveryUri?.ToString(),
        copy.HoldMessage, copy.HoldSinceUtc, copy.WithdrawalTriedAtUtc);

    private static ProviderApprovalResponse ToResponse(ProviderApprovalView view) => new(
        view.JobId, view.RequestFormatId, view.ProviderName, view.Phase, view.Message, view.Offer?.OfferId,
        view.Offer?.Confirmation,
        [.. (view.Offer?.Actions ?? []).Select(action => new ProviderApprovalActionResponse(
            action.Id, action.Label, action.AllowsCost, action.Cost?.State.ToString(), action.Cost?.Summary,
            action.Warnings, action.Acknowledgement, action.MaxCostBytes, action.Acknowledges is not null))],
        view.NextCheckAtUtc,
        view.Check is { } check ? new ProviderApprovalCheckResponse(check.Available, check.AvailableAtUtc, check.Remaining) : null,
        view.Authorization is { } authorization
            ? new ProviderApprovalAuthorizationResponse(
                authorization.State.ToString(), authorization.ActionId, authorization.AllowsCost,
                authorization.ApprovedAtUtc, authorization.ExpiresAtUtc, authorization.Profile.ToString(),
                authorization.MaxCostBytes)
            : null,
        view.CanApprove, view.CannotApproveReason, view.Unreachable, view.WithheldReason);
}
