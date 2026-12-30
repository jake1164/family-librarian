using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Contracts.Requests;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Web.Endpoints;

internal static class RequestEndpoints
{
    public static void MapRequestEndpoints(this IEndpointRouteBuilder app)
    {
        // Requests. Ownership is enforced inside BookRequestService, not here: these
        // routes only establish that a caller is authenticated and carries a token.
        app.MapGet("/api/v1/me/requests", ListMyRequestsAsync)
            .RequireAuthorization();

        var requests = app.MapGroup("/api/v1/requests")
            .RequireAuthorization()
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        requests.MapPost("/", CreateBookRequestAsync);
        requests.MapPost("/{requestId:guid}/transitions", ChangeBookRequestStatusAsync);
        requests.MapPost("/{requestId:guid}/needs-review/resolve", ResolveNeedsReviewAsync);
    }

    private static async Task<IResult> ListMyRequestsAsync(
        BookRequestService requests,
        CancellationToken cancellationToken)
    {
        var mine = await requests.ListMineAsync(cancellationToken);

        return Results.Ok(new BookRequestListResponse(
            mine.Where(request => request.IsActive).Select(request => ToRequestResponse(request)).ToArray(),
            mine.Where(request => !request.IsActive).Select(request => ToRequestResponse(request)).ToArray()));
    }

    private static async Task<IResult> CreateBookRequestAsync(
        CreateBookRequestRequest request,
        BookRequestService requests,
        CancellationToken cancellationToken)
    {
        if (!TryParseMediaTypes(request.Formats, out var mediaTypes))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["formats"] = ["Choose ebook, audiobook, or both."]
            });
        }

        var result = await requests.CreateAsync(
            request.WorkId,
            mediaTypes,
            request.Note,
            request.ConfirmDuplicate,
            request.ConfirmOwned,
            cancellationToken,
            request.VersionKind,
            request.VersionDetails,
            request.DeliveryTargetIds);

        return result.Outcome switch
        {
            CreateBookRequestOutcome.Created => Results.Created(
                $"/api/v1/me/requests#{result.Request!.Id}",
                ToRequestResponse(result.Request)),
            // 409, not an error: the request is legitimate but the user should see
            // the outstanding one first and confirm they still want another.
            CreateBookRequestOutcome.DuplicateWarning => Results.Conflict(
                new CreateBookRequestConflictResponse(
                    "Duplicate",
                    new BookRequestDuplicateResponse(
                        "You already have an outstanding request for this book.",
                        result.OverlappingFormats.Select(mediaType => mediaType.ToString()).ToArray(),
                        result.Request is null ? null : ToRequestResponse(result.Request)),
                    null)),
            // 409: the format is already in a linked library — the user should
            // confirm they still want a new acquisition rather than one being
            // created silently alongside the existing copy.
            CreateBookRequestOutcome.OwnedWarning => Results.Conflict(
                new CreateBookRequestConflictResponse(
                    "Owned",
                    null,
                    new BookRequestOwnedResponse(
                        "You already have this book in your library.",
                        result.OwnedFormats.Select(format => new BookRequestOwnedFormatResponse(
                            format.MediaType.ToString(),
                            format.ProviderId,
                            format.ExternalActionUri?.ToString())).ToArray()))),
            // 409 with the limit or pause that refused it, so the page can say why and when it lifts. Nothing was saved.
            CreateBookRequestOutcome.Restricted => Results.Conflict(
                new CreateBookRequestConflictResponse(
                    "Restricted", null, null, AcquisitionLimitEndpoints.ToDto(result.Restriction))),
            CreateBookRequestOutcome.WorkNotFound => Results.NotFound(),
            CreateBookRequestOutcome.Unauthenticated => Results.Unauthorized(),
            _ => Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["request"] = [result.Error ?? "That request could not be created."]
            })
        };
    }

    private static async Task<IResult> ChangeBookRequestStatusAsync(
        Guid requestId,
        ChangeBookRequestStatusRequest request,
        BookRequestService requests,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<RequestStatus>(request.Status, ignoreCase: true, out var status))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = ["That is not a request status."]
            });
        }

        var result = await requests.TransitionAsync(
            requestId,
            status,
            request.Reason,
            request.ExpectedVersion,
            cancellationToken);

        return result.Outcome switch
        {
            BookRequestCommandOutcome.Success => Results.Ok(ToRequestResponse(result.Request!)),
            BookRequestCommandOutcome.NotFound => Results.NotFound(),
            BookRequestCommandOutcome.Unauthenticated => Results.Unauthorized(),
            BookRequestCommandOutcome.Conflict or BookRequestCommandOutcome.Restricted =>
                Results.Conflict(new { message = result.Error }),
            _ => Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [result.Error ?? "That status change is not allowed."]
            })
        };
    }

    /// <summary>
    /// SELFSERV-1: the requester resolves their own "PreferenceAmbiguity"
    /// review -- pick a candidate ("get it anyway") or omit one ("keep
    /// looking"). Ownership is enforced inside <see cref="AutomaticRequestFulfillmentService"/>,
    /// same as every other route in this file.
    /// </summary>
    private static async Task<IResult> ResolveNeedsReviewAsync(
        Guid requestId,
        ResolveNeedsReviewRequest request,
        AutomaticRequestFulfillmentService fulfillment,
        IRequestRepository repository,
        ICurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        if (request.AlwaysAccept && request.CandidateId is null)
            return Results.BadRequest(new { message = "Choose Take it to save this preference." });
        var outcome = request.CandidateId is { } candidateId
            ? await fulfillment.ResolveWithPreferenceAsync(requestId, candidateId, request.ExpectedVersion, request.AlwaysAccept, cancellationToken)
            : await fulfillment.DismissPreferenceAmbiguityAsync(requestId, request.ExpectedVersion, cancellationToken);

        if (outcome == PreferenceAmbiguityResolutionOutcome.Unauthenticated || currentUser.UserId is not { } userId)
        {
            return Results.Unauthorized();
        }

        if (outcome == PreferenceAmbiguityResolutionOutcome.NotFound)
        {
            return Results.NotFound();
        }

        if (outcome == PreferenceAmbiguityResolutionOutcome.Deferred)
            return Results.Conflict(new { message = "Acquisitions are paused or at capacity right now. Your choice is still open; try again later." });
        if (outcome == PreferenceAmbiguityResolutionOutcome.Held)
            return Results.Conflict(new { message = "A librarian has another copy of this book on the way, so this one cannot start yet. Your choice is still open; try again later." });
        if (outcome == PreferenceAmbiguityResolutionOutcome.NotAsked)
            return Results.Conflict(new { message = "Your saved preference already accepts this choice. Another requester is being asked." });
        if (outcome == PreferenceAmbiguityResolutionOutcome.LibrarianReviewRequired)
            return Results.Conflict(new { message = "A librarian must verify this source's work identity before acquisition." });
        if (outcome == PreferenceAmbiguityResolutionOutcome.InvalidPreference)
            return Results.BadRequest(new { message = "This choice cannot be saved as a preference." });
        if (outcome == PreferenceAmbiguityResolutionOutcome.Conflict)
        {
            return Results.Conflict(new { message = "Someone else updated this request. Reload it before making another change." });
        }

        var view = await repository.FindViewAsync(requestId, userId, cancellationToken);
        return view is null ? Results.NotFound() : Results.Ok(ToRequestResponse(view));
    }

    private static bool TryParseMediaTypes(
        IReadOnlyList<string>? formats,
        out RequestMediaType[] mediaTypes)
    {
        mediaTypes = [];
        if (formats is null || formats.Count is 0 or > 2)
        {
            return false;
        }

        var parsed = new List<RequestMediaType>(formats.Count);
        foreach (var format in formats)
        {
            if (!Enum.TryParse<RequestMediaType>(format, ignoreCase: true, out var mediaType) ||
                !Enum.IsDefined(mediaType))
            {
                return false;
            }

            parsed.Add(mediaType);
        }

        mediaTypes = parsed.Distinct().ToArray();
        return true;
    }

    /// <summary>
    /// Shared with <see cref="AdminRequestEndpoints"/>, which wraps this same
    /// response in the administrative view rather than duplicating its shape.
    /// </summary>
    internal static BookRequestResponse ToRequestResponse(
        BookRequestView request,
        IReadOnlyList<RequestStatus>? availableTransitions = null,
        bool administrator = false) => new(
        request.Id,
        request.WorkId,
        request.WorkTitle,
        request.Authors,
        request.CoverUrl,
        request.IsResolvedReport ? "Resolved" : request.Status.ToString(),
        request.IsResolvedReport
            ? "The wrong copy was removed and the book is being looked for again."
            : DescribeStatus(request.Status),
        request.IsActive,
        request.Formats
            .Select(format => new BookRequestFormatResponse(
                format.Id,
                format.MediaType.ToString(),
                format.Status.ToString(),
                format.Progress?.Code,
                format.Progress?.Description,
                format.ExternalActionUri?.ToString(),
                // The attention detail names sources and policy; it is the administrator's own view only.
                administrator ? ToAttentionResponse(format.Attention) : null))
            .ToArray(),
        request.RequesterNote,
        request.AdminNote,
        request.RequestedAtUtc,
        request.StatusChangedAtUtc,
        (availableTransitions ?? BookRequestService.RequesterTransitionsFrom(request.Status))
            .Where(status => !request.RequiresManualFulfillment || status != RequestStatus.PendingAcquisition)
            .Select(status => status.ToString())
            .ToArray(),
        request.Version,
        request.RequesterCount,
        request.RequiresManualFulfillment,
        request.VersionKind,
        request.VersionDetails,
        request.DeliveryTargetIds,
        request.KindleDeliveries?.Select(kindle => new KindleDeliveryResponse(
            kindle.AttemptId,
            kindle.Status.ToString(),
            kindle.FailureReason,
            kindle.AttemptNumber,
            kindle.ConfirmationStatus.ToString(),
            kindle.KindleName,
            kindle.KindleDeleted)).ToArray(),
        request.NeedsReview is { } needsReview
            ? new NeedsReviewResponse(
                needsReview.Category.ToString(),
                needsReview.Candidates
                    .Select(candidate => new RequestReviewCandidateResponse(
                        candidate.CandidateId, candidate.Title, candidate.Author, candidate.Language, candidate.Details))
                    .ToArray(),
                needsReview.Reason, needsReview.QuestionKind?.ToString(), needsReview.QuestionFormatId,
                needsReview.CanAnswer, needsReview.WaitingForRequesterCount, needsReview.CanSavePreference)
            : null);

    internal static FormatAttentionResponse? ToAttentionResponse(FormatAttentionView? attention) =>
        attention is null
            ? null
            : new(
                attention.Code,
                attention.Attention.ToString(),
                attention.Reason == RequestAttentionReason.None ? null : attention.Reason.ToString(),
                attention.AdminText,
                attention.Label,
                attention.ActionableCandidateCount,
                attention.BlockedCandidateCount,
                attention.SourceNames ?? [],
                attention.BlockedReasons ?? [],
                attention.CanRetryWithdrawal);

    // Plain language for a family, not the enum name. The status itself travels
    // separately so the client never has to parse this sentence.
    private static string DescribeStatus(RequestStatus status) => status switch
    {
        RequestStatus.PendingAcquisition => "We’re checking trusted sources and preparing a safe copy when one is available.",
        RequestStatus.NeedsReview => "A librarian is reviewing this request.",
        RequestStatus.NotAvailable => "The librarian could not find this one for now.",
        RequestStatus.Cancelled => "You cancelled this request.",
        RequestStatus.Available => "Available in the family library.",
        _ => status.ToString()
    };
}
