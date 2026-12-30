namespace FamilyLibrarian.Domain.Acquisition;

/// <summary>
/// An immutable record of one provider lookup made for a requested format.
/// This is deliberately separate from an acquisition job: a lookup may find
/// nothing, be blocked by source availability, or surface candidates for review
/// without ever downloading a file.
/// </summary>
public sealed class ProviderAttempt
{
    private const string ConfiguredTrackLimitMarker = "configured track limit";

    private ProviderAttempt()
    {
    }

    public ProviderAttempt(
        Guid requestId,
        Guid requestFormatId,
        string providerId,
        ProviderAttemptOutcome outcome,
        string summary,
        DateTimeOffset attemptedAtUtc,
        DateTimeOffset? nextEligibleCheckAtUtc,
        Guid? providerAcquisitionJobId = null)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            throw new ArgumentException("A provider id is required.", nameof(providerId));
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            throw new ArgumentException("A summary is required.", nameof(summary));
        }

        RequestId = requestId;
        RequestFormatId = requestFormatId;
        ProviderId = providerId.Trim().ToLowerInvariant();
        Outcome = outcome;
        Summary = summary.Length <= 512 ? summary : summary[..512];
        AttemptedAtUtc = attemptedAtUtc;
        NextEligibleCheckAtUtc = nextEligibleCheckAtUtc;
        ProviderAcquisitionJobId = providerAcquisitionJobId;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid RequestId { get; private set; }

    public Guid RequestFormatId { get; private set; }

    public string ProviderId { get; private set; } = null!;

    public ProviderAttemptOutcome Outcome { get; private set; }

    public string Summary { get; private set; } = null!;

    public DateTimeOffset AttemptedAtUtc { get; private set; }

    /// <summary>
    /// Null means this provider will not automatically recheck this format.
    /// </summary>
    public DateTimeOffset? NextEligibleCheckAtUtc { get; private set; }

    /// <summary>
    /// The provider download this row is about, when it is about one. It only lets the page work out, when it is shown,
    /// whether a "submitted" row's download has since ended; the row itself is never updated. Null for lookups that
    /// started no download, and for rows recorded before the link existed.
    /// </summary>
    public Guid? ProviderAcquisitionJobId { get; private set; }

    /// <summary>
    /// True only when this lookup searched the source completely and successfully and found nothing eligible. A failed,
    /// blocked, rate-limited, partial or deferred lookup is false, even when its outcome reads "nothing found". The row
    /// that sends a request to a librarian because every offered copy was already tried reads "failed" and can be true:
    /// its lookup did succeed.
    /// </summary>
    public bool FoundNoEligibleSource { get; private set; }

    /// <summary>Set once, before the row is first saved.</summary>
    public ProviderAttempt AsConclusivelyEmpty()
    {
        FoundNoEligibleSource = true;
        return this;
    }

    /// <summary>
    /// True when the source itself failed: it could not be reached, answered wrongly, or refused us. A failed row without
    /// this is about one request (a copy that failed its checks, a choice no longer offered) and says nothing about the source.
    /// </summary>
    public bool SourceFailed { get; private set; }

    /// <summary>Set once, before the row is first saved.</summary>
    public ProviderAttempt AsSourceFailure(bool sourceFailed = true)
    {
        SourceFailed = sourceFailed;
        return this;
    }

    /// <summary>
    /// True when this lookup found a copy it did not download because a usable restricted copy was waiting for an
    /// administrator (the "ask me when a restricted copy exists" setting). Only such a row is made due again when
    /// that hold ends for any reason; a lookup that found nothing, or failed, keeps its own schedule.
    /// </summary>
    public bool HeldForRestrictedCopy { get; private set; }

    /// <summary>Set once, before the row is first saved.</summary>
    public ProviderAttempt AsHeldForRestrictedCopy()
    {
        HeldForRestrictedCopy = true;
        return this;
    }

    /// <summary>
    /// Categorizes an administrator-visible problem without changing the
    /// append-only attempt ledger's persisted shape. A blocked lookup is a
    /// local policy/configuration decision; a failed lookup is an operational
    /// problem only when the source itself failed (<see cref="SourceFailed"/>).
    /// </summary>
    /// <remarks>
    /// Older automatic Gutenberg attempts recorded a configured audiobook
    /// track limit as a failure. Keep recognizing that precise legacy message
    /// so an operator does not mistake their own limit for an outage.
    /// </remarks>
    public ProviderAttemptIssueKind? IssueKind => Outcome switch
    {
        ProviderAttemptOutcome.Blocked => ProviderAttemptIssueKind.Configuration,
        ProviderAttemptOutcome.Failed when Summary.Contains(
            ConfiguredTrackLimitMarker, StringComparison.OrdinalIgnoreCase) =>
            ProviderAttemptIssueKind.Configuration,
        ProviderAttemptOutcome.Failed when SourceFailed => ProviderAttemptIssueKind.Operational,
        ProviderAttemptOutcome.Paused => ProviderAttemptIssueKind.Operational,
        _ => null
    };
}

public enum ProviderAttemptOutcome
{
    NoMatch,
    CandidatesFound,
    Acquired,

    /// <summary>
    /// A protocol-v2 external-provider job was durably submitted and is
    /// being tracked by the background poller — not yet acquired, not
    /// failed. Distinct from <see cref="Acquired"/> because no file exists
    /// yet.
    /// </summary>
    Submitted,
    Failed,
    Blocked,

    /// <summary>
    /// One automatically fetched copy failed its checks and Family Librarian
    /// is moving on to the next ranked candidate (PROVIDER-7).
    /// </summary>
    /// <remarks>
    /// Deliberately not <see cref="Failed"/>: nothing is wrong that a person
    /// must fix. It is a recoverable step in a bounded loop, so it has no
    /// <see cref="ProviderAttempt.IssueKind"/> and is not drawn as an error.
    /// The terminal case -- the attempt limit is spent -- is still recorded as
    /// <see cref="Failed"/>.
    /// </remarks>
    Retrying,
    Paused,
    Resumed,

    /// <summary>
    /// An approved or approvable copy's job ended at the source before anything downloaded (the approval ran out, it was
    /// withdrawn or blocked, or the download was refused). Not a failed acquisition and not an attempt: nothing was
    /// ruled out, and normal acquisition continues.
    /// </summary>
    ApprovalEnded
}

/// <summary>The kind of administrator action an unsuccessful provider attempt needs.</summary>
public enum ProviderAttemptIssueKind
{
    Configuration,
    Operational
}
