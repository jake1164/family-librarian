using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Audit;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// The one trusted path for an administrator to attach a file to a request,
/// before any provider can return one.
/// </summary>
/// <remarks>
/// Validates the request/format, then delegates staging to
/// <see cref="AcquisitionStagingService"/> — the same staging path a bundled
/// provider's automated fetch (M11) now also uses.
/// </remarks>
public sealed class ManualImportService(
    IRequestRepository requests,
    AcquisitionStagingService staging,
    ICurrentAdministrator administrator,
    ICurrentUser currentUser,
    IClock clock)
{
    private const string ManualProviderId = "manual";

    public async Task<ManualImportResult> ImportAsync(
        Guid requestId,
        Guid requestFormatId,
        Stream fileContent,
        string originalFilename,
        CancellationToken cancellationToken)
    {
        // A manual upload carries administrator attestation of the file's identity, so the service
        // enforces the role itself instead of relying only on the route that calls it. Fail closed:
        // a non-administrator neither stages a file nor gains attestation authority.
        // The administrator's identity comes from the authenticated context, never from the caller's input,
        // and is recorded on the asset as the origin of this upload.
        if (!administrator.IsAdministrator || currentUser.UserId is not { } administratorUserId)
        {
            return ManualImportResult.Invalid("Only an administrator can attach a file to a request manually.");
        }

        var request = await requests.FindRequestForAdminAsync(requestId, cancellationToken);
        if (request is null)
        {
            return ManualImportResult.Invalid("That request does not exist.");
        }

        var format = request.Formats.FirstOrDefault(format => format.Id == requestFormatId);
        if (format is null)
        {
            return ManualImportResult.Invalid("That format is not part of this request.");
        }

        // An administrator supplying the file is resolving the request, not starting an acquisition workflow: no pause or
        // slot applies. The format counts as outstanding again while the file is checked and published.
        format.ResumeAcquisition(clock.UtcNow);

        return await staging.StageAsync(
            request,
            format,
            fileContent,
            originalFilename,
            ManualProviderId,
            AuditActions.ManualImportStaged,
            candidateTitle: null,
            candidateAuthor: null,
            // The caller is a confirmed, authenticated administrator (checked above), who chose this specific file.
            provenance: AssetProvenance.ManualUpload(administratorUserId),
            cancellationToken);
    }
}

public sealed record ManualImportResult(
    ManualImportOutcome Outcome,
    Guid? AcquisitionJobId,
    Guid? MediaAssetId,
    string? Error)
{
    /// <summary>
    /// Every staged asset id for this result — the single id as a one-element
    /// list for an ordinary import, or every track of a bundle. Empty for a
    /// non-success outcome.
    /// </summary>
    public IReadOnlyList<Guid> MediaAssetIds { get; init; } = [];

    /// <summary>The source itself failed (unreachable, transfer cut off), as opposed to something about this copy or request.</summary>
    public bool SourceFailed { get; init; }

    public static ManualImportResult Success(Guid jobId, Guid assetId) =>
        new(ManualImportOutcome.Success, jobId, assetId, null) { MediaAssetIds = [assetId] };

    /// <summary>A multi-file acquisition (e.g. a chaptered audiobook) staged as one bundle.</summary>
    public static ManualImportResult SuccessBundle(Guid jobId, IReadOnlyList<Guid> assetIds) =>
        new(ManualImportOutcome.Success, jobId, assetIds.Count > 0 ? assetIds[0] : null, null)
        {
            MediaAssetIds = assetIds
        };

    public static ManualImportResult Invalid(string error) =>
        new(ManualImportOutcome.Invalid, null, null, error);

    public static ManualImportResult DuplicateDetected() =>
        new(
            ManualImportOutcome.DuplicateDetected,
            null,
            null,
            "A file with the same content has already been staged for this format.");

    public static ManualImportResult WaitingForSecurityScanner() =>
        new(
            ManualImportOutcome.WaitingForSecurityScanner,
            null,
            null,
            "A required security scanner is unavailable. Try again once it has recovered.");

    public static ManualImportResult TransferInterrupted() =>
        new(
            ManualImportOutcome.TransferInterrupted,
            null,
            null,
            "The audiobook archive transfer was interrupted. An automatic retry is scheduled; the saved byte offset will be resumed when the source provides a stable validator and range support.")
        { SourceFailed = true };

    public static ManualImportResult LowConfidenceMatchConfirmationRequired() =>
        new(
            ManualImportOutcome.LowConfidenceMatchConfirmationRequired,
            null,
            null,
            "We found a likely match by title and author, not a verified identifier. " +
            "Confirm you want to fetch this copy, or try a different source instead.");

    /// <summary>
    /// <see cref="ExternalReleasePolicy"/> flagged this candidate's release
    /// evidence (a collection, a sample, an abridged mismatch) — independent
    /// of match confidence, since even a verified identifier match can point
    /// at the wrong release. <paramref name="reason"/> is
    /// <see cref="ExternalReleaseVerdict.Reason"/>.
    /// </summary>
    public static ManualImportResult ReleaseConfirmationRequired(string? reason) =>
        new(
            ManualImportOutcome.ReleaseConfirmationRequired,
            null,
            null,
            (reason ?? "This release may not be what you expect.") +
            " Confirm you want to fetch it anyway, or try a different source instead.");

    /// <summary>
    /// A protocol-v2 external-provider acquisition was durably submitted and
    /// is now tracked by <see cref="ProviderAcquisitionJobId"/> — no file
    /// exists yet, and none of the usual staging/security-pipeline steps
    /// have run. The background poller (<c>AcquisitionJobPollingService</c>)
    /// drives the job to completion and stages it once the provider reports
    /// <c>completed</c>.
    /// </summary>
    public static ManualImportResult AcquisitionInProgress(Guid providerAcquisitionJobId) =>
        new(ManualImportOutcome.AcquisitionInProgress, null, null, null)
        {
            ProviderAcquisitionJobId = providerAcquisitionJobId
        };

    /// <summary>
    /// Nothing was started: the queue is paused, every workflow slot is busy, or there is no outstanding capacity. Not a
    /// failure of the copy or the source, so it must never be recorded as one or send a request to review.
    /// </summary>
    public static ManualImportResult Deferred(string reason) =>
        new(ManualImportOutcome.Deferred, null, null, reason);

    /// <summary>Another copy of the format is approved for download; an administrator must say to start this one anyway.</summary>
    public static ManualImportResult CompetingDownloadAcknowledgementRequired() =>
        new(
            ManualImportOutcome.CompetingDownloadAcknowledgementRequired,
            null,
            null,
            "Another copy of this format is already approved for download. If this one arrives first, the approved " +
            "download is cancelled, and anything already spent to make it eligible is not recovered.");

    /// <summary>
    /// The source's own policy refuses this candidate: <c>availability: blocked</c> at search time, or the synchronous
    /// <c>403 POLICY_BLOCKED</c> when the submission is made. Nothing was downloaded and nothing was started, so it is
    /// neither a failed acquisition nor a failed source: it must never be recorded as one.
    /// <paramref name="message"/> is <see cref="Providers.CandidatePolicy.BlockedMessage(Catalog.FulfillmentOption)"/>.
    /// </summary>
    public static ManualImportResult PolicyBlocked(string message) =>
        new(ManualImportOutcome.PolicyBlocked, null, null, message);

    /// <summary>
    /// True when nothing was started and nothing went wrong: the queue is full, a person is asked to confirm or
    /// acknowledge something, or the source's own policy refused the copy before it was sent. None of these is source
    /// activity, so none may be recorded in the provider ledger as a failed acquisition. A new outcome must be classified
    /// here deliberately.
    /// </summary>
    public bool IsQuestionOrRefusalNotFailure => SearchAgain || BlockingJobId is not null || Outcome is
        ManualImportOutcome.Deferred
        or ManualImportOutcome.CompetingDownloadAcknowledgementRequired
        or ManualImportOutcome.LowConfidenceMatchConfirmationRequired
        or ManualImportOutcome.ReleaseConfirmationRequired
        or ManualImportOutcome.PolicyBlocked;

    /// <summary>Set only for <see cref="ManualImportOutcome.AcquisitionInProgress"/> — see <see cref="AcquisitionInProgress"/>.</summary>
    public Guid? ProviderAcquisitionJobId { get; init; }

    public bool SearchAgain { get; init; }

    public Guid? BlockingJobId { get; init; }
}

public enum ManualImportOutcome
{
    Success,
    Invalid,
    DuplicateDetected,
    WaitingForSecurityScanner,
    TransferInterrupted,
    LowConfidenceMatchConfirmationRequired,
    AcquisitionInProgress,
    ReleaseConfirmationRequired,
    Deferred,
    CompetingDownloadAcknowledgementRequired,
    PolicyBlocked
}
