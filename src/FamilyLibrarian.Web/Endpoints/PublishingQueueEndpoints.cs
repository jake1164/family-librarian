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
        publishingQueue.MapPost("/library-imports/{id:guid}/recheck", RecheckLibraryImportAsync);
        publishingQueue.MapPost("/deliveries/{id:guid}/recheck", RecheckDeliveryAsync);
        publishingQueue.MapPost("/delivery-attempts/{id:guid}/retry", RetryDeliveryAttemptAsync);
    }

    private static async Task<IResult> GetPublishingQueueAsync(
        PublishingQueueService service, IAudiobookshelfSettingsStore audiobookshelfSettings, CancellationToken cancellationToken)
    {
        var snapshot = await service.ListAsync(cancellationToken);
        var settings = await audiobookshelfSettings.FindAsync(cancellationToken);
        return Results.Ok(new PublishingQueueResponse(
            snapshot.LibraryImports.Select(ToLibraryImportResponse).ToArray(),
            snapshot.Deliveries.Select(view => ToDeliveryResponse(view, settings)).ToArray(),
            snapshot.DeliveryAttempts.Select(ToDeliveryAttemptResponse).ToArray()));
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
        view.CurrentTargetEnabled);
}
