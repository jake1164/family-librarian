using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Delivery;
using FamilyLibrarian.Domain.Notifications;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Notifications;

/// <summary>
/// Owns the rules for recording, collapsing, and clearing notifications.
/// Callers only describe *what* happened; this decides whether that becomes
/// a new row or recurs an existing one.
/// </summary>
public sealed class NotificationService(
    INotificationRepository repository,
    ICurrentUser currentUser,
    IClock clock,
    AdministratorAlerts? alerts = null)
{
    public Task RecordAcquisitionQuestionAsync(Guid userId, Guid requestId, string workTitle, string question, CancellationToken cancellationToken) =>
        UpsertAsync(NotificationAudience.SingleUser, userId, NotificationCategories.AcquisitionQuestion, NotificationSeverity.Warning,
            $"A choice about \"{workTitle}\"", question, NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    /// <summary>
    /// Tells administrators that a supervised search found copies waiting for their decision. It is the same kind of
    /// attention as a review, so it follows the same delivery choices; the requester is told nothing about the source.
    /// </summary>
    public Task RecordSupervisedCopiesFoundAsync(Guid requestId, string workTitle, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.AdminBroadcast, null, NotificationCategories.RequestNeedsReview, NotificationSeverity.Warning,
            $"\"{workTitle}\": a copy needs your approval",
            "A restricted copy needs your approval. Open the request to review it and see the current download status.",
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    /// <summary>
    /// A source ended an approval, or one that was given no longer applies, before anything downloaded. Said once per
    /// request, to administrators only, in the source's neutral terms; the source's own words are limited to its message.
    /// </summary>
    public async Task RecordApprovalEndedAsync(
        Guid requestId, string workTitle, string detail, CancellationToken cancellationToken)
    {
        var title = $"\"{workTitle}\": the approval ended";
        await UpsertAsync(
            NotificationAudience.AdminBroadcast, null, NotificationCategories.ApprovalEnded, NotificationSeverity.Warning,
            title, detail, NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);
        if (alerts is not null)
            await alerts.SendAsync(requestId, title, detail, cancellationToken);
    }

    /// <summary>
    /// A source stopped waiting for an approved download to be allowed. It keeps the copy, so an administrator resumes
    /// or cancels it.
    /// </summary>
    public async Task RecordApprovalPausedAsync(
        Guid requestId, string workTitle, string detail, CancellationToken cancellationToken)
    {
        var title = $"\"{workTitle}\": waiting has paused";
        await UpsertAsync(
            NotificationAudience.AdminBroadcast, null, NotificationCategories.ApprovalEnded, NotificationSeverity.Warning,
            title, detail, NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);
        if (alerts is not null)
            await alerts.SendAsync(requestId, title, detail, cancellationToken);
    }

    /// <summary>A source that offered no choice for a waiting copy, as at an account limit, offers one again.</summary>
    public async Task RecordApprovalAvailableAsync(
        Guid requestId, string workTitle, string detail, CancellationToken cancellationToken)
    {
        var title = $"\"{workTitle}\": the waiting copy can be chosen again";
        await UpsertAsync(
            NotificationAudience.AdminBroadcast, null, NotificationCategories.ApprovalAvailable, NotificationSeverity.Warning,
            title, detail, NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);
        if (alerts is not null)
            await alerts.SendAsync(requestId, title, detail, cancellationToken);
    }

    /// <summary>An approval was given while another copy of the same format was already downloading.</summary>
    public Task RecordApprovalConflictAsync(Guid requestId, string workTitle, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.AdminBroadcast, null, NotificationCategories.ApprovalConflict, NotificationSeverity.Warning,
            $"\"{workTitle}\": two copies are being downloaded",
            "An approval was given while another copy of the same format was already downloading. Both may finish, and " +
            "anything the approval used up may not be recovered.",
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    public Task RecordRequestNeedsReviewAsync(
        Guid requestId, string workTitle, string? reason, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.AdminBroadcast,
            recipientUserId: null,
            NotificationCategories.RequestNeedsReview,
            NotificationSeverity.Warning,
            title: $"\"{workTitle}\" needs review",
            detail: reason,
            subjectType: NotificationSubjectTypes.BookRequest,
            subjectId: requestId.ToString(),
            cancellationToken);

    /// <summary>
    /// SELFSERV-1: notifies the requester that there is one copy for them to
    /// take or leave -- additive alongside the unconditional
    /// admin-broadcast <see cref="RecordRequestNeedsReviewAsync"/> call an
    /// admin can still resolve it from, never a replacement for it.
    /// </summary>
    public Task RecordPreferenceAmbiguityAsync(
        Guid userId, Guid requestId, string workTitle, string? reason, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.SingleUser,
            userId,
            NotificationCategories.RequestPreferenceAmbiguity,
            NotificationSeverity.Info,
            title: $"A choice about \"{workTitle}\"",
            detail: reason,
            subjectType: NotificationSubjectTypes.BookRequest,
            subjectId: requestId.ToString(),
            cancellationToken);

    /// <summary>
    /// AUTOFIND 2c: a later search found a copy that needs no answer, so the question put to the requester is withdrawn
    /// ("found a standalone copy; no answer needed").
    /// </summary>
    public Task RecordReviewWithdrawnAsync(
        Guid userId, Guid requestId, string workTitle, string? reason, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.SingleUser,
            userId,
            NotificationCategories.RequestReviewWithdrawn,
            NotificationSeverity.Info,
            title: $"A copy of \"{workTitle}\" was found; no answer needed",
            detail: reason,
            subjectType: NotificationSubjectTypes.BookRequest,
            subjectId: requestId.ToString(),
            cancellationToken);

    /// <summary>Tells a requester their delivered copy was taken out as the wrong book and is being looked for again.</summary>
    public Task RecordWrongCopyRemovedAsync(Guid userId, Guid requestId, string workTitle, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.SingleUser,
            userId,
            NotificationCategories.RequestStatusChanged,
            NotificationSeverity.Warning,
            $"\"{workTitle}\": the wrong copy was removed",
            "It is being looked for again. If you already have the wrong copy on a Kindle or another device, delete it there.",
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    public Task RecordRequestStatusForUserAsync(
        Guid userId, Guid requestId, string workTitle, RequestStatus to, CancellationToken cancellationToken)
    {
        var (severity, title) = to switch
        {
            RequestStatus.Available => (NotificationSeverity.Info, $"\"{workTitle}\" is available"),
            RequestStatus.NotAvailable => (NotificationSeverity.Warning, $"\"{workTitle}\" could not be found"),
            _ => ((NotificationSeverity?)null, (string?)null)
        };

        if (severity is null)
        {
            return Task.CompletedTask;
        }

        return UpsertAsync(
            NotificationAudience.SingleUser,
            recipientUserId: userId,
            NotificationCategories.RequestStatusChanged,
            severity.Value,
            title!,
            detail: null,
            subjectType: NotificationSubjectTypes.BookRequest,
            subjectId: requestId.ToString(),
            cancellationToken);
    }

    /// <summary>
    /// KINDLE-7: asks the requesting user to confirm a submitted Kindle send
    /// actually arrived on-device. Raised once per <c>DeliveryAttempt</c> --
    /// a retry after <c>ReportMissing</c> creates a new attempt row, so this
    /// naturally fires again for it rather than needing a separate re-ask path.
    /// </summary>
    public Task RecordKindleDeliverySubmittedAsync(
        Guid userId, Guid attemptId, string? bookTitle, CancellationToken cancellationToken, string? kindleName = null) =>
        UpsertAsync(
            NotificationAudience.SingleUser,
            userId,
            NotificationCategories.KindleDeliveryConfirmationRequested,
            NotificationSeverity.Info,
            title: bookTitle is { } title
                ? $"Did \"{title}\" arrive on {DescribeKindle(kindleName)}?"
                : $"Did your book arrive on {DescribeKindle(kindleName)}?",
            detail: $"It was sent to {DescribeKindle(kindleName)}. Let us know if it doesn't show up so it can be retried.",
            subjectType: NotificationSubjectTypes.DeliveryAttempt,
            subjectId: attemptId.ToString(),
            cancellationToken);

    /// <summary>How a message names a Kindle: by its own name once the user has given it one.</summary>
    public static string DescribeKindle(string? name) =>
        string.IsNullOrWhiteSpace(name) || name == DeliveryTargetService.DefaultName
            ? "your Kindle"
            : $"your Kindle \"{name}\"";

    /// <summary>
    /// Clears the recipient's in-app prompt once they answer whether this
    /// submitted Kindle delivery arrived. The prompt is keyed to the attempt,
    /// so answering one retry must not clear another attempt's prompt.
    /// </summary>
    public async Task DismissKindleDeliveryConfirmationAsync(
        Guid userId, Guid attemptId, CancellationToken cancellationToken)
    {
        var notification = await repository.FindLatestAsync(
            NotificationAudience.SingleUser,
            userId,
            NotificationCategories.KindleDeliveryConfirmationRequested,
            NotificationSubjectTypes.DeliveryAttempt,
            attemptId.ToString(),
            cancellationToken);
        if (notification is null)
        {
            return;
        }

        var receipt = await repository.FindReceiptAsync(notification.Id, userId, cancellationToken);
        if (receipt is null)
        {
            receipt = new NotificationReceipt(notification.Id, userId);
            await repository.AddReceiptAsync(receipt, cancellationToken);
        }

        receipt.Dismiss(clock.UtcNow);
        await repository.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Admin-facing counterpart to <see cref="RecordKindleDeliverySubmittedAsync"/>:
    /// raised when a delivery attempt has no automatic path forward left -- a
    /// terminal failure, an ambiguous submission, or a user's report-missing --
    /// and needs a human to act from the /admin/publishing queue. Keyed on
    /// the attempt's stable <c>DeliveryId</c> rather than the attempt row
    /// itself so a retry recurs the same notification instead of piling up a
    /// fresh one per attempt.
    /// </summary>
    public Task RecordDeliveryNeedsAttentionAsync(
        Guid deliveryId, string? bookTitle, string reason, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.AdminBroadcast,
            recipientUserId: null,
            NotificationCategories.DeliveryNeedsAttention,
            NotificationSeverity.Warning,
            title: bookTitle is { } title
                ? $"Kindle delivery of \"{title}\" needs attention"
                : "A Kindle delivery needs attention",
            detail: reason,
            subjectType: NotificationSubjectTypes.DeliveryAttempt,
            subjectId: deliveryId.ToString(),
            cancellationToken);

    /// <summary>
    /// What a follow notice claims, honestly: the book entered Family Librarian's catalog, which says nothing about when it was
    /// published, so it may be an older title. Not a release announcement.
    /// </summary>
    private const string CatalogAdditionDetail = "This book was added to Family Librarian's catalog and may be an older title.";

    /// <summary>
    /// TRACKING-1: tells one follower of a Series that a newly resolved Work
    /// joined it. Called once per follower per new entry -- keying on the
    /// new Work's id rather than the stable Series id means this is never
    /// collapsed by <see cref="UpsertAsync"/>'s normal recur behavior, by
    /// design (an unrelated later entry must not silently absorb this one).
    /// </summary>
    public Task RecordSeriesEntryAddedAsync(
        Guid followerUserId,
        Guid seriesId,
        string seriesName,
        Guid newWorkId,
        string newWorkTitle,
        CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.SingleUser,
            followerUserId,
            NotificationCategories.SeriesNewEntryDetected,
            NotificationSeverity.Info,
            title: $"Added to the catalog: \"{newWorkTitle}\" in {seriesName}",
            detail: CatalogAdditionDetail + " You're following this series.",
            subjectType: NotificationSubjectTypes.Work,
            subjectId: newWorkId.ToString(),
            cancellationToken);

    /// <summary>Author-follow counterpart to <see cref="RecordSeriesEntryAddedAsync"/>.</summary>
    public Task RecordAuthorWorkAddedAsync(
        Guid followerUserId,
        Guid authorId,
        string authorName,
        Guid newWorkId,
        string newWorkTitle,
        CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.SingleUser,
            followerUserId,
            NotificationCategories.AuthorNewWorkDetected,
            NotificationSeverity.Info,
            title: $"Added to the catalog: \"{newWorkTitle}\" by {authorName}",
            detail: CatalogAdditionDetail + " You're following this author.",
            subjectType: NotificationSubjectTypes.Work,
            subjectId: newWorkId.ToString(),
            cancellationToken);

    /// <summary>
    /// Admin-facing alert raised by <c>ExternalProviderHealthPollService</c>'s
    /// independent background probe on a transition into non-operational --
    /// the passive Sources-page chip alone only helps an admin already
    /// looking at it. Keyed on the provider's own stable id so a later
    /// still-down poll tick recurs (never duplicates) this same event; the
    /// caller only invokes this on an actual transition, not every tick, so
    /// a persistently broken provider doesn't un-dismiss its own
    /// notification every cycle.
    /// </summary>
    public Task RecordProviderHealthDegradedAsync(
        Guid providerId, string providerName, string reason, CancellationToken cancellationToken) =>
        UpsertAsync(
            NotificationAudience.AdminBroadcast,
            recipientUserId: null,
            NotificationCategories.ProviderHealthDegraded,
            NotificationSeverity.Warning,
            title: $"{providerName} needs attention",
            detail: reason,
            subjectType: NotificationSubjectTypes.ExternalProvider,
            subjectId: providerId.ToString(),
            cancellationToken);

    /// <summary>Tells administrators, once per request, that a better copy of a delivered book that looks incomplete was found.</summary>
    public Task RecordBetterCopyAvailableAsync(Guid requestId, string workTitle, CancellationToken cancellationToken) =>
        UpsertAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.BetterCopyAvailable, NotificationSeverity.Info,
            $"A better copy of \"{workTitle}\" may be available",
            "The copy in the library shows signs of being incomplete, and a stronger one was found. Nothing has been changed.",
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    /// <summary>Tells administrators that a delivered copy was replaced by a better one in the library.</summary>
    public Task RecordLibraryUpgradedAsync(Guid requestId, string workTitle, CancellationToken cancellationToken) =>
        UpsertAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.LibraryUpgraded, NotificationSeverity.Info,
            $"\"{workTitle}\" was upgraded", "A better copy was delivered and confirmed in the library, and the incomplete one was removed.",
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    /// <summary>Tells administrators that an upgrade stopped and what state the library was left in.</summary>
    public Task RecordUpgradeStoppedAsync(Guid requestId, string workTitle, string reason, CancellationToken cancellationToken) =>
        UpsertAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.UpgradeStopped, NotificationSeverity.Warning,
            $"The upgrade of \"{workTitle}\" stopped", reason, NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    /// <summary>Tells administrators that a better copy replaced one that was waiting for a person, so the review needs no action.</summary>
    public Task RecordBetterCopyFoundAsync(Guid requestId, string workTitle, CancellationToken cancellationToken) =>
        UpsertAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.BetterCopyFound, NotificationSeverity.Info,
            $"A better copy of \"{workTitle}\" was found",
            "It passed its checks, so the review was withdrawn and the held copy it replaces will be removed.",
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);

    /// <summary>
    /// Admin alert that the staging disk is under its safety floor. One alert per day at most: a persistent shortage must not
    /// bring a dismissed notification back every maintenance pass.
    /// </summary>
    public async Task RecordStorageLowAsync(string detail, CancellationToken cancellationToken)
    {
        var existing = await repository.FindLatestAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.StorageLow,
            NotificationSubjectTypes.Storage, "disk", cancellationToken);
        if (existing is not null && clock.UtcNow - existing.LastOccurredAtUtc < TimeSpan.FromHours(24))
        {
            return;
        }

        await UpsertAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.StorageLow, NotificationSeverity.Warning,
            "Disk space is low", detail, NotificationSubjectTypes.Storage, "disk", cancellationToken);
    }

    /// <summary>Tells administrators, once per request, that a held copy waiting for a person will be removed on a given date.</summary>
    public async Task RecordHeldCopyExpiringAsync(Guid requestId, string workTitle, DateTimeOffset removalDateUtc, CancellationToken cancellationToken)
    {
        var existing = await repository.FindLatestAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.HeldCopyExpiring,
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);
        if (existing is not null)
        {
            return;
        }

        await UpsertAsync(NotificationAudience.AdminBroadcast, null, NotificationCategories.HeldCopyExpiring, NotificationSeverity.Info,
            $"A held copy of \"{workTitle}\" will be removed",
            $"It is waiting for a person and will be removed on {removalDateUtc:yyyy-MM-dd}. Release it before then to keep it; otherwise the request goes back to automatic search.",
            NotificationSubjectTypes.BookRequest, requestId.ToString(), cancellationToken);
    }

    public async Task<IReadOnlyList<NotificationView>> ListForViewerAsync(
        bool isAdmin, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return [];
        }

        var rows = await repository.ListForViewerAsync(userId, isAdmin, cancellationToken);
        return rows
            .Where(row => row.Receipt?.DismissedAtUtc is null)
            .Select(row => new NotificationView(
                row.Event.Id,
                row.Event.Category,
                row.Event.Severity,
                row.Event.Title,
                row.Event.Detail,
                row.Event.SubjectType,
                row.Event.SubjectId,
                row.Event.RepeatCount,
                row.Event.OccurredAtUtc,
                row.Event.LastOccurredAtUtc,
                IsRead: row.Receipt?.ReadAtUtc is not null))
            .ToArray();
    }

    public async Task MarkReadAsync(Guid notificationEventId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return;
        }

        var receipt = await GetOrCreateReceiptAsync(notificationEventId, userId, cancellationToken);
        receipt.MarkRead(clock.UtcNow);
        await repository.SaveChangesAsync(cancellationToken);
    }

    public async Task DismissAsync(Guid notificationEventId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return;
        }

        var receipt = await GetOrCreateReceiptAsync(notificationEventId, userId, cancellationToken);
        receipt.Dismiss(clock.UtcNow);
        await repository.SaveChangesAsync(cancellationToken);
    }

    public async Task DismissAllAsync(bool isAdmin, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return;
        }

        var rows = await repository.ListForViewerAsync(userId, isAdmin, cancellationToken);
        var now = clock.UtcNow;

        foreach (var (evt, receipt) in rows)
        {
            if (receipt is null)
            {
                var created = new NotificationReceipt(evt.Id, userId);
                created.Dismiss(now);
                await repository.AddReceiptAsync(created, cancellationToken);
            }
            else if (receipt.DismissedAtUtc is null)
            {
                receipt.Dismiss(now);
            }
        }

        await repository.SaveChangesAsync(cancellationToken);
    }

    private async Task UpsertAsync(
        NotificationAudience audience,
        Guid? recipientUserId,
        string category,
        NotificationSeverity severity,
        string title,
        string? detail,
        string? subjectType,
        string? subjectId,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var existing = await repository.FindLatestAsync(
            audience, recipientUserId, category, subjectType, subjectId, cancellationToken);

        if (existing is null)
        {
            await repository.AddAsync(
                new NotificationEvent(
                    audience, recipientUserId, category, severity, title, detail, subjectType, subjectId, now),
                cancellationToken);
        }
        else
        {
            existing.Recur(now, title, detail);
            var receipts = await repository.ListReceiptsAsync(existing.Id, cancellationToken);
            if (receipts.Count > 0)
            {
                await repository.RemoveReceiptsAsync(receipts, cancellationToken);
            }
        }

        await repository.SaveChangesAsync(cancellationToken);
    }

    private async Task<NotificationReceipt> GetOrCreateReceiptAsync(
        Guid notificationEventId, Guid userId, CancellationToken cancellationToken)
    {
        var receipt = await repository.FindReceiptAsync(notificationEventId, userId, cancellationToken);
        if (receipt is not null)
        {
            return receipt;
        }

        receipt = new NotificationReceipt(notificationEventId, userId);
        await repository.AddReceiptAsync(receipt, cancellationToken);
        return receipt;
    }
}
