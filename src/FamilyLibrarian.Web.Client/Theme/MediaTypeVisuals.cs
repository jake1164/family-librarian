using MudBlazor;

namespace FamilyLibrarian.Web.Client.Theme;

/// <summary>
/// Single source of truth for how request/format status and Ebook/Audiobook
/// media type are drawn wherever they appear as a chip. Chip color always
/// means status (grey = inactive/cancelled, blue = waiting, amber = needs
/// attention, green = available/done, red = failed/not available); media
/// type is conveyed by icon instead of color so the two never compete for
/// the same visual channel. See docs/07-ui-conventions.md before changing
/// this mapping, and prefer the FormatStatusChip, RequestStatusChip, or
/// MediaTypeChip component (FamilyLibrarian.Web.Client.Requests) over a
/// hand-rolled MudChip.
/// </summary>
public static class MediaTypeVisuals
{
    /// <summary>
    /// A settings card's health chip. Missing setup is said even while the feature is off, because that is what stops it
    /// being turned on.
    /// </summary>
    public static string HealthLabel(bool enabled, bool configured, bool? succeeded, bool checking = false) =>
        !configured ? "Needs setup" : !enabled ? "Off" : checking ? "Checking…" : succeeded switch
        {
            true => "Healthy",
            false => "Issue",
            _ => "Not checked"
        };

    public static Color HealthColor(bool enabled, bool configured, bool? succeeded, bool checking = false) =>
        !configured ? Color.Warning : !enabled ? Color.Default : checking ? Color.Info : succeeded switch
        {
            true => Color.Success,
            false => Color.Error,
            _ => Color.Default
        };

    /// <summary>One named readiness check (Passed, Failed, Unverified, NotChecked). Unverified is amber: not shown as passed, not claimed as failed.</summary>
    public static Color ReadinessCheckColor(string result) => result switch
    {
        "Passed" => Color.Success,
        "Failed" => Color.Error,
        "Unverified" => Color.Warning,
        _ => Color.Default
    };

    public static string ReadinessCheckLabel(string result) => result switch
    {
        "Passed" => "Passed",
        "Failed" => "Failed",
        "Unverified" => "Unverified",
        _ => "Not checked"
    };

    /// <summary>A CWA import: available is done (green), failed is red, waiting for the library is amber.</summary>
    public static Color LibraryImportColor(string status) => status switch
    {
        "Available" => Color.Success,
        "Failed" => Color.Error,
        "AwaitingVerification" or "Publishing" => Color.Warning,
        _ => Color.Default
    };

    /// <summary>An Audiobookshelf delivery on the publishing activity page. NeedsReview means the upload may have arrived: amber, never red.</summary>
    public static Color AudiobookshelfDeliveryColor(string status) => status switch
    {
        "Delivered" => Color.Success,
        "Failed" => Color.Error,
        "NeedsReview" => Color.Warning,
        "Uploading" or "Verifying" => Color.Info,
        _ => Color.Default
    };

    public static string AudiobookshelfDeliveryLabel(string status) => status switch
    {
        "NeedsReview" => "Needs review",
        "Verifying" => "Waiting for library",
        _ => status
    };

    public static Color GutenbergCatalogColor(string status) => status switch
    {
        "Queued" or "CheckingUpdates" or "Downloading" or "Decompressing" or "Parsing" or "Importing" or "Purging" => Color.Info,
        "Retrying" or "SourceNotUpdated" => Color.Warning,
        "Completed" => Color.Success,
        "Failed" => Color.Error,
        _ => Color.Default
    };

    public static string GutenbergCatalogLabel(string status) => status switch
    {
        "CheckingUpdates" => "Checking changes",
        "SourceNotUpdated" => "Source not updated",
        "Completed" => "Ready",
        "Failed" => "Refresh failed",
        "NeverSynced" => "Not downloaded",
        "Purging" => "Deleting records",
        _ => status
    };

    public static string SourceLastActionLabel(string outcome) => outcome switch
    {
        "Submitted" => "Download requested",
        "Acquired" => "Copy received",
        "CandidatesFound" => "Candidates found",
        "NoMatch" => "Nothing found",
        "Blocked" => "Lookup blocked",
        "Failed" => "Attempt failed",
        "Retrying" => "Another copy requested",
        "Paused" => "Downloads paused",
        "Resumed" => "Downloads resumed",
        _ => "Activity recorded"
    };

    public static Color SourceStateColor(string state) => state switch
    {
        "Searching" or "Checking" or "Downloading" or "Processing" or "Working" or "Queued" or "Waiting" => Color.Info,
        "WaitingForAction" or "NeedsSetup" or "Limited" => Color.Warning,
        "Unavailable" => Color.Error,
        _ => Color.Default
    };

    public static string SourceStateLabel(string state) => state switch
    {
        "WaitingForAction" => "Action needed",
        "NeedsSetup" => "Needs setup",
        "Limited" => "Limited operations",
        "Unchecked" => "Not checked",
        _ => state
    };

    public static string KindleLabel(string status, string? confirmationStatus = null) => status switch
    {
        "Submitted" => confirmationStatus switch
        {
            "Confirmed" => "Received",
            "ReportedMissing" => "Sent, but not received",
            _ => "Sent — receipt unconfirmed"
        },
        "Pending" => "Waiting to send",
        "Submitting" => "Sending",
        "Failed" => "Delivery failed",
        "SubmissionUnknown" => "Send outcome unknown",
        "Cancelled" => "Cancelled",
        _ => status
    };

    public static Color KindleColor(string status, string? confirmationStatus = null) => status switch
    {
        "Submitted" => confirmationStatus switch
        {
            "Confirmed" => Color.Success,
            "ReportedMissing" => Color.Error,
            _ => Color.Info
        },
        "SubmissionUnknown" => Color.Warning,
        "Pending" or "Submitting" => Color.Info,
        "Failed" => Color.Error,
        _ => Color.Default
    };

    // ---- Provider-activity outcomes -----------------------------------------
    // The provider-activity ledger records one row per automatic lookup. Its
    // outcome vocabulary is its own (it is not a request or format status), so
    // it has its own mapping here rather than being folded into StatusColor --
    // but it follows the same colour rule: blue is "in progress, nothing to
    // do", amber is "needs attention", green is done, red is a real failure.
    // The crucial distinction is Submitted/Retrying (blue) versus Failed (red):
    // the retry loop deliberately moves on from a bad copy without a person,
    // and drawing that as an error taught administrators to ignore red.

    public static Color AttemptOutcomeColor(string outcome) => outcome switch
    {
        "Acquired" => Color.Success,
        "Submitted" or "Retrying" or "CandidatesFound" or "Resumed" => Color.Info,
        "Blocked" or "Paused" => Color.Warning,
        "Failed" => Color.Error,
        // Display-only: a step that is over. Grey, because nothing about it needs attention now.
        "Finished" or "MovedOn" or "ApprovalEnded" => Color.Default,
        _ => Color.Default
    };

    public static string AttemptOutcomeLabel(string outcome) => outcome switch
    {
        "NoMatch" => "Nothing found",
        "CandidatesFound" => "Candidates found",
        "Acquired" => "Acquired",
        "Submitted" => "In progress",
        "Retrying" => "Trying next copy",
        "Failed" => "Failed",
        "Blocked" => "Blocked",
        "Paused" => "Paused",
        "Resumed" => "Resumed",
        "Finished" => "Finished",
        "MovedOn" => "Moved on",
        "ApprovalEnded" => "Approval ended",
        _ => outcome
    };

    /// <summary>
    /// Says in one line whether a person needs to do anything, because the
    /// colour alone has never been enough to tell an error from a step working
    /// as designed.
    /// </summary>
    public static string AttemptOutcomeHint(string outcome) => outcome switch
    {
        "NoMatch" => "The source had nothing for this request. It will be asked again later; nothing needs doing.",
        "CandidatesFound" => "The source found possible copies. A librarian chooses among them.",
        "Acquired" => "A copy was fetched and sent through the security checks.",
        "Submitted" => "A copy is being fetched. Nothing needs doing.",
        "Retrying" => "A copy didn't work out and the next best one is already being tried. Nothing needs doing.",
        "Failed" => "This did not work and a librarian needs to look at it.",
        "Blocked" => "A setting stopped this lookup. Check the source's configuration.",
        "Paused" => "Acquisition is paused. Check the provider's reported reason.",
        "Resumed" => "The provider's pause has cleared.",
        "Finished" => "This download has ended; the row after it says how.",
        "MovedOn" => "The next copy was tried after this step; the rows after it say what happened.",
        "ApprovalEnded" => "An approval ended before anything downloaded. Nothing was ruled out and no attempt was used; the copy can be approved again.",
        _ => outcome
    };

    /// <summary>
    /// An icon so the state is not carried by colour alone (colour-blind
    /// administrators, and the text-only places this row is copied into).
    /// </summary>
    public static string AttemptOutcomeIcon(string outcome) => outcome switch
    {
        "Acquired" => Icons.Material.Filled.CheckCircle,
        "Submitted" => Icons.Material.Filled.HourglassEmpty,
        "Retrying" => Icons.Material.Filled.Sync,
        "Failed" => Icons.Material.Filled.Error,
        "Blocked" => Icons.Material.Filled.Block,
        "Paused" => Icons.Material.Filled.Pause,
        "Resumed" => Icons.Material.Filled.PlayArrow,
        "Finished" => Icons.Material.Filled.History,
        "MovedOn" => Icons.Material.Filled.Redo,
        "ApprovalEnded" => Icons.Material.Filled.EventBusy,
        "CandidatesFound" => Icons.Material.Filled.Search,
        "NoMatch" => Icons.Material.Filled.SearchOff,
        _ => Icons.Material.Filled.Info
    };

    public static string Icon(string mediaType) => mediaType switch
    {
        "Ebook" => Icons.Material.Filled.MenuBook,
        "Audiobook" => Icons.Material.Filled.Headphones,
        _ => Icons.Material.Filled.Description
    };

    /// <summary>
    /// Covers both request-level status (PendingAcquisition, NeedsReview,
    /// NotAvailable, Cancelled, Available) and format-level status
    /// (Requested, NotAvailable, Cancelled, Available) — the two vocabularies
    /// share the same meaning for every value except PendingAcquisition/
    /// Requested, which fall through to <paramref name="progressCode"/> for a
    /// more specific color once acquisition is under way.
    /// </summary>
    public static Color StatusColor(string status, string? progressCode = null) => status switch
    {
        "Available" or "Trusted" or "Archived" or "Passed" or "Resolved" => Color.Success,
        // A better copy of a delivered book (library upgrades): found and waiting for a person (or about to start) needs attention;
        // fetching, delivering and removing the old copy are the system working; replaced is done; set aside is settled.
        "Proposed" => Color.Warning,
        "Acquiring" or "Publishing" or "Verified" => Color.Info,
        "Completed" => Color.Success,
        "Dismissed" => Color.Default,
        "Quarantine" or "Processing" or "Scanning" or "AwaitingScan" => Color.Info,
        "Unmatched" or "ReviewRequired" or "ScanInterrupted" or "ScanIncomplete" or "ScanStalled" => Color.Warning,
        "Rejected" or "Destroyed" or "Failed" => Color.Error,
        "NeedsReview" => Color.Warning,
        "NotAvailable" => Color.Error,
        // A held copy the automatic search has already moved past: settled, nothing to decide.
        "Cancelled" or "RuledOut" => Color.Default,
        "PendingAcquisition" or "Requested" => ProgressColor(progressCode),
        _ => Color.Default
    };

    public static Color ProgressColor(string? progressCode) => progressCode switch
    {
        "SecurityCheckFailed" or "PublishingNeedsAttention" or "AcquisitionFailed" => Color.Error,
        // Moving on to the next copy is the system working, not a failure.
        // A book no source has yet is waiting, not failed.
        "AcquisitionRetrying" or "AwaitingSource" => Color.Info,
        "AwaitingApproval" or "ApprovalPaused" or "SecurityReviewRequired" or "IdentityReviewRequired" or "AwaitingProviderAction" or "AcquisitionPaused" or "NoAcceptableCopy" or "AcquisitionQuestionOpen" or "ApprovedHeldAction" => Color.Warning,
        "Available" => Color.Success,
        _ => Color.Info
    };

    /// <summary>Short, scannable label for a status chip. Not the same as the
    /// family-facing StatusDescription sentence, which stays as-is on pages
    /// where a full sentence reads naturally to the person who asked.</summary>
    public static string StatusLabel(string status) => status switch
    {
        "SubmissionUnknown" => "Send outcome unknown",
        "AwaitingScan" => "Awaiting scan",
        "NotScanned" => "No scan recorded",
        "ScanInterrupted" => "Retry required",
        "ScanStalled" => "Scan stalled",
        "ScanIncomplete" => "Scan incomplete",
        "ReviewRequired" => "Review required",
        "Passed" => "Scan passed",
        "Failed" => "Scan failed",
        "Destroyed" => "File deleted",
        "Unmatched" => "Identity review required",
        "RuledOut" => "Ruled out",
        "Proposed" => "Better copy found",
        "Acquiring" => "Fetching",
        "Publishing" => "Delivering",
        "Verified" => "Removing old copy",
        "Completed" => "Upgraded",
        "Dismissed" => "Set aside",
        "PendingAcquisition" or "Requested" => "Waiting",
        "NeedsReview" => "Needs review",
        "NotAvailable" => "Not available",
        "Cancelled" => "Cancelled",
        "Resolved" => "Resolved",
        "Available" => "Available",
        _ => status
    };

    /// <summary>
    /// A search-result availability badge's color, keyed by
    /// <c>FulfillmentOptionResponse.OptionKind</c> -- a distinct vocabulary
    /// from request/format status above (a search candidate hasn't been
    /// requested yet), kept as its own mapping rather than folded into
    /// <see cref="StatusColor"/> so the two vocabularies can't be confused.
    /// </summary>
    public static Color OptionKindColor(string optionKind) => optionKind switch
    {
        "Owned" => Color.Success,
        "DirectAcquisition" or "Availability" => Color.Info,
        "StoreOffer" or "ExternalAction" => Color.Default,
        _ => Color.Default
    };

    /// <summary>Whether a source marked a copy that needs approval as downloadable when it was searched.</summary>
    public static string DownloadLabel(bool downloadable) => downloadable ? "Downloadable" : "Not downloadable yet";

    public static Color DownloadColor(bool downloadable) => downloadable ? Color.Success : Color.Info;

    public static string DownloadIcon(bool downloadable) =>
        downloadable ? Icons.Material.Filled.ArrowDownward : Icons.Material.Filled.HourglassEmpty;

    /// <summary>"Free" is claimed only for a public-domain copy; any other obtainable copy is described neutrally.</summary>
    public static string OptionKindLabel(string optionKind, bool isPublicDomain) => optionKind switch
    {
        "Owned" => "In your library",
        "DirectAcquisition" => isPublicDomain ? "Free to get" : "Copies found",
        "Availability" => "Available",
        "StoreOffer" => "For purchase",
        "ExternalAction" => "Found elsewhere",
        _ => optionKind
    };
}
