using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Contracts.Acquisition;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// Approving a provider's copy, and asking it to check again (docs/04 §8c). Administrator only, with anti-forgery
/// protection: nothing else, no background service, assistant or message reply, reaches these actions. The source's
/// own rules still apply to it; these checks govern this application's administrators.
/// </summary>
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

    /// <summary>
    /// A page an administrator may open, from text the source supplied. The client library drops one that breaks these
    /// rules; they are checked again here, and again in the browser.
    /// </summary>
    internal static bool IsSafe(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    private static ProviderApprovalsResponse ToResponse(ProviderApprovalSummary summary) => new(
        [.. summary.Approvals.Select(ToResponse)],
        [.. summary.History.Select(record => new ProviderApprovalEventResponse(
            record.ProviderAcquisitionJobId, record.OccurredAtUtc, record.Type, record.Origin, record.ActionId,
            record.AllowsCost, record.Acknowledged, record.ShownCostSummary, record.Warnings,
            record.ObservedCostSummary, record.Message))]);

    private static ProviderApprovalResponse ToResponse(ProviderApprovalView view) => new(
        view.JobId, view.RequestFormatId, view.ProviderName, view.Phase, view.Message, view.Offer?.OfferId,
        view.Offer?.Confirmation,
        [.. (view.Offer?.Actions ?? []).Select(action => new ProviderApprovalActionResponse(
            action.Id, action.Label, action.AllowsCost, action.Cost?.State.ToString(), action.Cost?.Summary,
            action.Warnings, action.Acknowledgement))],
        view.Link is { } link && IsSafe(link.Uri) ? new ProviderApprovalLinkResponse(link.Uri.AbsoluteUri, link.Label) : null,
        view.NextCheckAtUtc,
        view.Check is { } check ? new ProviderApprovalCheckResponse(check.Available, check.AvailableAtUtc, check.Remaining) : null,
        view.Authorization is { } authorization
            ? new ProviderApprovalAuthorizationResponse(
                authorization.State.ToString(), authorization.ActionId, authorization.AllowsCost,
                authorization.ApprovedAtUtc, authorization.ExpiresAtUtc)
            : null,
        view.CanApprove, view.CannotApproveReason, view.Unreachable);
}
