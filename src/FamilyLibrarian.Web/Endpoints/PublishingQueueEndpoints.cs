using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// What happened after an approved file was handed to CWA or Audiobookshelf,
/// plus a recheck for anything not yet confirmed.
/// </summary>
internal static class PublishingQueueEndpoints
{
    public static void MapPublishingQueueEndpoints(this IEndpointRouteBuilder app)
    {
        var publishingQueue = app.MapGroup("/api/v1/admin/publishing")
            .RequireAuthorization("Admin")
            .AddEndpointFilter<AntiforgeryEndpointFilter>();

        publishingQueue.MapGet("/queue", GetPublishingQueueAsync);
        publishingQueue.MapGet("/history", GetPublishingHistoryAsync);
        publishingQueue.MapPost("/library-imports/{id:guid}/recheck", RecheckLibraryImportAsync);
        publishingQueue.MapPost("/deliveries/{id:guid}/recheck", RecheckDeliveryAsync);
        publishingQueue.MapPost("/deliveries/{id:guid}/link-existing", LinkExistingDeliveryAsync);
        publishingQueue.MapPost("/delivery-attempts/{id:guid}/retry", RetryDeliveryAttemptAsync);
    }

    /// <summary>
    /// The current work: everything not yet resolved, in full, whatever the history is showing. Finished records are in
    /// <see cref="GetPublishingHistoryAsync"/>.
    /// </summary>
    private static async Task<IResult> GetPublishingQueueAsync(
        PublishingQueueService service, IAudiobookshelfSettingsStore audiobookshelfSettings, CancellationToken cancellationToken)
    {
        var snapshot = await service.ListCurrentAsync(cancellationToken);
        var settings = await audiobookshelfSettings.FindAsync(cancellationToken);
        return Results.Ok(new PublishingQueueResponse(
            snapshot.LibraryImports.Select(ToLibraryImportResponse).ToArray(),
            snapshot.Deliveries.Select(view => ToDeliveryResponse(view, settings)).ToArray(),
            snapshot.DeliveryAttempts.Select(ToDeliveryAttemptResponse).ToArray()));
    }

    /// <summary>
    /// One page of the finished publishing records, newest first, filtered by destination, status and title. The count, the
    /// filtering and the page are all computed by the database; an out-of-range page returns the last one.
    /// </summary>
    private static async Task<IResult> GetPublishingHistoryAsync(
        PublishingHistoryService service, IAudiobookshelfSettingsStore audiobookshelfSettings, CancellationToken cancellationToken,
        string? destination = null, string? status = null, string? title = null,
        int page = 1, int pageSize = PublishingHistoryPaging.DefaultPageSize)
    {
        var problems = new Dictionary<string, string[]>();
        PublishingDestination? destinationFilter = null;
        if (!string.IsNullOrWhiteSpace(destination))
        {
            if (Enum.TryParse<PublishingDestination>(destination, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            {
                destinationFilter = parsed;
            }
            else
            {
                problems["destination"] = ["Choose CWA, Audiobookshelf or Kindle."];
            }
        }

        var statusFilter = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
        if (statusFilter is not null && !PublishingHistoryStatuses.IsKnown(statusFilter))
        {
            problems["status"] = ["That status is not one the history records."];
        }

        if (title is { Length: > PublishingHistoryPaging.MaximumTitleLength })
        {
            problems["title"] = [$"A title filter is at most {PublishingHistoryPaging.MaximumTitleLength} characters."];
        }

        if (page < 1)
        {
            problems["page"] = ["The page starts at 1."];
        }

        if (!PublishingHistoryPaging.PageSizes.Contains(pageSize))
        {
            problems["pageSize"] = [$"The page size is one of {string.Join(", ", PublishingHistoryPaging.PageSizes)}."];
        }

        if (problems.Count > 0)
        {
            return Results.ValidationProblem(problems);
        }

        var result = await service.ListAsync(
            new PublishingHistoryFilter(destinationFilter, statusFilter, title), page, pageSize, cancellationToken);
        var settings = await audiobookshelfSettings.FindAsync(cancellationToken);
        return Results.Ok(new PublishingHistoryResponse(
            result.Items.Select(item => new PublishingHistoryItemResponse(
                item.Destination.ToString(),
                item.LibraryImport is null ? null : ToLibraryImportResponse(item.LibraryImport),
                item.Delivery is null ? null : ToDeliveryResponse(item.Delivery, settings),
                item.DeliveryAttempt is null ? null : ToDeliveryAttemptResponse(item.DeliveryAttempt),
                item.Attempts.Select(ToDeliveryAttemptResponse).ToArray())).ToArray(),
            result.TotalCount,
            result.Page,
            result.PageSize));
    }

    private static async Task<IResult> RecheckLibraryImportAsync(
        Guid id, CwaPublishingService service, CancellationToken cancellationToken) =>
        await service.RecheckAsync(id, cancellationToken) ? Results.NoContent() : Results.NotFound();

    /// <summary>
    /// Retry publishing (a failed delivery) and Recheck (one awaiting the library or held for review). A held delivery is only
    /// uploaded again when the caller says a possible duplicate is acceptable, as the Kindle retry does.
    /// </summary>
    private static async Task<IResult> RecheckDeliveryAsync(
        Guid id, AudiobookshelfPublishingService service, CancellationToken cancellationToken,
        bool confirmPossibleDuplicate = false) =>
        await service.RecheckAsync(id, cancellationToken, confirmPossibleDuplicate) ? Results.NoContent() : Results.NotFound();

    private static async Task<IResult> LinkExistingDeliveryAsync(
        Guid id, LinkAudiobookshelfItemRequest request, AudiobookshelfPublishingService service,
        CancellationToken cancellationToken)
    {
        var outcome = await service.LinkExistingItemAsync(id, request.ItemId, request.Confirmed, cancellationToken);
        return outcome switch
        {
            AudiobookshelfRecoveryOutcome.Linked => Results.NoContent(),
            AudiobookshelfRecoveryOutcome.NotFound => Results.NotFound(),
            AudiobookshelfRecoveryOutcome.InvalidSelection => Results.Problem(
                detail: "Enter the Audiobookshelf item ID and confirm you checked the edition.",
                statusCode: StatusCodes.Status400BadRequest),
            AudiobookshelfRecoveryOutcome.NotHeld => RecoveryConflict("This delivery is no longer held for review or is being checked."),
            AudiobookshelfRecoveryOutcome.AssetsUnavailable => RecoveryConflict("The verified source files are unavailable."),
            AudiobookshelfRecoveryOutcome.DestinationUnavailable => RecoveryConflict("Open or restore the Audiobookshelf destination for this delivery."),
            _ => RecoveryConflict("Family Librarian could not verify a matching audiobook in the expected library and folder. Check the item ID and the audiobook’s metadata.")
        };
    }

    private static IResult RecoveryConflict(string message) =>
        Results.Problem(detail: message, statusCode: StatusCodes.Status409Conflict);

    private static async Task<IResult> RetryDeliveryAttemptAsync(
        Guid id, DeliveryAttemptService service, CancellationToken cancellationToken,
        bool confirmPossibleDuplicate = false) =>
        await service.AdminRetryAsync(id, cancellationToken, confirmPossibleDuplicate) ? Results.NoContent() : Results.NotFound();

    internal static LibraryImportResponse ToLibraryImportResponse(LibraryImportView view) => new(
        view.Id,
        view.RequestId,
        view.WorkId,
        view.WorkTitle,
        view.OriginalFilename,
        view.Status.ToString(),
        view.ExternalBookId,
        view.FailureReason,
        view.CreatedAtUtc,
        view.CompletedAtUtc);

    /// <summary>
    /// A delivered item links through the destination's configured address (its public URL when set), so a base path such as
    /// <c>/audiobookshelf</c> is kept. Built here because the browser is never given the destination's settings.
    /// </summary>
    internal static AudiobookshelfDeliveryResponse ToDeliveryResponse(AudiobookshelfDeliveryView view) =>
        ToDeliveryResponse(view, null);

    internal static AudiobookshelfDeliveryResponse ToDeliveryResponse(
        AudiobookshelfDeliveryView view, AudiobookshelfSettings? settings) => new(
        view.Id,
        view.RequestId,
        view.WorkId,
        view.WorkTitle,
        view.OriginalFilename,
        view.Status.ToString(),
        view.ExternalItemId,
        view.FailureReason,
        view.CreatedAtUtc,
        view.CompletedAtUtc,
        view.Status == AudiobookshelfDeliveryStatus.Delivered
            ? ExternalLibraryLinks.BuildAudiobookshelfItemLink(settings, view.ExternalItemId)?.AbsoluteUri
            : null);

    internal static DeliveryAttemptResponse ToDeliveryAttemptResponse(DeliveryAttemptView view) => new(
        view.Id,
        view.RequestId,
        view.WorkId,
        view.WorkTitle,
        view.RequesterDisplayName,
        view.RequesterEmail,
        view.ExternalBookId,
        view.Status.ToString(),
        view.AttemptNumber,
        view.FailureReason,
        view.CreatedAtUtc,
        view.CompletedAtUtc,
        view.DeliveryId,
        view.ConfirmationStatus.ToString(),
        view.ConfirmedAtUtc,
        view.IsLatest,
        view.CanRetry,
        view.NextAutomaticRetryAtUtc,
        view.AutomaticRetriesExhausted,
        view.NeedsAttention,
        view.Provider,
        view.BookFormat,
        view.Convert,
        view.StartedAtUtc,
        view.CurrentTargetAddress,
        view.CurrentTargetEnabled,
        view.KindleName,
        view.KindleDeleted);
}
