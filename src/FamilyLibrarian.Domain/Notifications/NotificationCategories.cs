namespace FamilyLibrarian.Domain.Notifications;

public static class NotificationCategories
{
    public const string AcquisitionQuestion = "request.acquisition_question";
    public const string RequestNeedsReview = "request.needs_review";
    public const string RequestStatusChanged = "request.status_changed";

    /// <summary>
    /// SELFSERV-1: sent to the requester (in addition to the admin-broadcast
    /// <see cref="RequestNeedsReview"/>, which still fires unconditionally --
    /// additive, not exclusive) when a request needs a
    /// <c>RequestReviewCategory.PreferenceAmbiguity</c> decision only they, or
    /// an admin, can make.
    /// </summary>
    public const string RequestPreferenceAmbiguity = "request.preference_ambiguity";

    /// <summary>AUTOFIND 2c: tells a requester the question put to them is withdrawn because a copy that needs no answer was found.</summary>
    public const string RequestReviewWithdrawn = "request.review_withdrawn";

    /// <summary>
    /// KINDLE-7: sent once a <c>DeliveryAttempt</c> reaches
    /// <c>DeliveryAttemptStatus.Submitted</c>, asking the user to confirm it
    /// actually arrived on their Kindle -- distinct from
    /// <see cref="RequestStatusChanged"/>, which only reports the book being
    /// added to the library.
    /// </summary>
    public const string KindleDeliveryConfirmationRequested = "delivery.kindle_confirmation_requested";

    /// <summary>
    /// Admin-facing counterpart to <see cref="KindleDeliveryConfirmationRequested"/>:
    /// raised when a delivery attempt has no automatic path forward left (a
    /// terminal failure, an ambiguous submission, or a user's report-missing)
    /// and needs a human to act from the /admin/publishing queue.
    /// </summary>
    public const string DeliveryNeedsAttention = "delivery.needs_attention";

    /// <summary>
    /// TRACKING-1: raised for every active follower of a Series when a newly
    /// resolved Work joins it. Keyed by subject id on the new Work (not the
    /// stable Series), so by design it is never collapsed/recurred the way
    /// every other category here is -- an explicit product decision that
    /// series-follow and author-follow notifications are independent and not
    /// deduplicated against each other or against themselves.
    /// </summary>
    public const string SeriesNewEntryDetected = "following.series_entry_added";

    /// <summary>Author-follow counterpart to <see cref="SeriesNewEntryDetected"/>:
    /// raised for every active follower of an Author when a newly resolved
    /// Work is credited to them.</summary>
    public const string AuthorNewWorkDetected = "following.author_work_added";

    /// <summary>
    /// Raised by <c>ExternalProviderHealthPollService</c>'s independent
    /// background probe when a registered external provider transitions
    /// from operational to not (unreachable or an
    /// undecryptable stored credential) -- not fired again on every
    /// still-down poll tick, only the transition, so recurring never
    /// un-dismisses a still-broken provider's notification every cycle.
    /// </summary>
    public const string ProviderHealthDegraded = "provider.health_degraded";

    /// <summary>The disk holding staged files is below its safety floor; new downloads wait and safe clean-up runs sooner.</summary>
    public const string StorageLow = "storage.low";

    /// <summary>A better copy of an already delivered, apparently incomplete book was found; nothing has changed yet.</summary>
    public const string BetterCopyAvailable = "request.better_copy_available";

    /// <summary>A delivered copy was replaced by a better one, confirmed in the library before the old one was removed.</summary>
    public const string LibraryUpgraded = "request.library_upgraded";

    /// <summary>An automatic upgrade of a delivered copy stopped; the detail says what the library was left holding.</summary>
    public const string UpgradeStopped = "request.upgrade_stopped";

    /// <summary>A later search found a better copy that passed its checks and replaced one waiting for a person.</summary>
    public const string BetterCopyFound = "request.better_copy_found";

    /// <summary>An approval ended, or no longer applies, before anything downloaded (administrators only).</summary>
    public const string ApprovalEnded = "request.approval_ended";

    /// <summary>A waiting copy that could not be approved or resumed for a while can be again. Administrators only.</summary>
    public const string ApprovalAvailable = "request.approval_available";

    /// <summary>An approval was given while another copy of the same format was already downloading.</summary>
    public const string ApprovalConflict = "request.approval_conflict";

    /// <summary>A held copy waiting for a person is half way to its automatic removal date.</summary>
    public const string HeldCopyExpiring = "storage.held_copy_expiring";
}

public static class NotificationSubjectTypes
{
    public const string BookRequest = "book_request";
    public const string DeliveryAttempt = "delivery_attempt";
    public const string Work = "work";
    public const string ExternalProvider = "external_provider";
    public const string Storage = "storage";
}
