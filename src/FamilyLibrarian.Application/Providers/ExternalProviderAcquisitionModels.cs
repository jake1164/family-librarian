using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Providers;

/// <summary>Protocol v2 §8's <c>POST /acquire</c> request body.</summary>
public sealed record ExternalAcquireRequest(
    Guid RequestId,
    string CandidateReference,
    string? CandidateRevision,
    string? AcquireToken,
    RequestMediaType MediaType,
    bool AcquireWithdrawal = false,
    bool PersistentApproval = false);

public enum ProviderAcquireOutcome
{
    Accepted,

    /// <summary>
    /// The synchronous 409 <c>CANDIDATE_CHANGED</c> case (protocol v2 §8) —
    /// the specific acquire attempt must not be retried as-is, but the
    /// candidate should be invalidated and the request re-searched, not
    /// treated as permanently dead.
    /// </summary>
    CandidateChanged,

    /// <summary>
    /// The synchronous <c>403 POLICY_BLOCKED</c> refusal (protocol v2 §8): the source's own policy does not allow this
    /// exact copy, and it created no job. Definitive that this submission was not accepted, so the saved intent is
    /// settled rather than replayed. It is a policy decision, not a failed download, an outage or a spent attempt.
    /// </summary>
    PolicyBlocked
}

/// <summary>A replay conflicted with a different request under the same idempotency key.</summary>
public sealed class ExternalProviderSubmissionConflictException(string message) : Exception(message);

/// <summary>A provider response broke the protocol (for example an unrecognized lifecycle state), so retrying the same call would not help.</summary>
public sealed class ExternalProviderProtocolException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <param name="RefusalMessage">
/// For <see cref="ProviderAcquireOutcome.PolicyBlocked"/> only: the provider's own explanation, already cleaned of
/// control characters and bounded. Null when it gave none. Untrusted display text, never a reason to act.
/// </param>
public sealed record ExternalProviderAcquireSubmission(
    ProviderAcquireOutcome Outcome,
    string? JobId,
    ProviderAcquisitionJobLifecycleState? State,
    string? Phase,
    int? PollAfterSeconds,
    string? RefusalMessage = null)
{
    public static ExternalProviderAcquireSubmission Accepted(
        string jobId, ProviderAcquisitionJobLifecycleState state, string? phase, int? pollAfterSeconds) =>
        new(ProviderAcquireOutcome.Accepted, jobId, state, phase, pollAfterSeconds);

    public static readonly ExternalProviderAcquireSubmission CandidateChanged =
        new(ProviderAcquireOutcome.CandidateChanged, null, null, null, null);

    /// <summary>A provider's definite refusal of this exact copy by its own policy. No job was created.</summary>
    public static ExternalProviderAcquireSubmission PolicyBlocked(string? message) =>
        new(ProviderAcquireOutcome.PolicyBlocked, null, null, null, null, message);
}

/// <summary>
/// The conclusive answer of <c>POST /acquire/withdraw</c>. A <see cref="JobId"/> is the job that accepted the key; none means
/// the provider closed the key without an acceptance receipt (<c>204</c>). Anything else is a thrown failure, never an answer.
/// </summary>
public sealed record ExternalProviderAcquireWithdrawal(string? JobId)
{
    public bool KeyClosed => JobId is null;
}

/// <summary>Protocol v2 §8's <c>waiting</c>/<c>user-interaction</c> object.</summary>
/// <param name="Approval">The supervised-acquisition choices on offer (§8c), when there are any.</param>
public sealed record ProviderInteraction(
    string? Type, string? Message, DateTimeOffset? ExpiresAtUtc, bool? ResumeSupported, string? ActionUrl,
    ProviderApprovalOffer? Approval = null,
    ProviderActionLink? Link = null,
    DateTimeOffset? NextCheckAtUtc = null,
    ProviderCheckOffer? Check = null);

public sealed record ProviderProgress(double? Percent, long? BytesCompleted, long? BytesTotal, string? Message);

/// <summary>Protocol v2 §8's structured <c>error</c> object.</summary>
public sealed record ProviderJobError(
    string? Code, string? Message, bool? Retryable, int? RetryAfterSeconds, string? DetailsJson);

public sealed record ExternalProviderJobStatus(
    string JobId,
    ProviderAcquisitionJobLifecycleState State,
    string? Phase,
    ProviderInteraction? Interaction,
    ProviderProgress? Progress,
    ProviderJobError? Error,
    int? PollAfterSeconds,
    ProviderAuthorization? Authorization = null,
    IReadOnlyList<ProviderJobEvent>? Events = null,
    // The row of GET /accounts this job belongs to (docs/04 §8d). Opaque and case-sensitive; null when not stated.
    string? AccountId = null);

/// <summary>One entry from protocol v2 §8a's <c>GET /acquire/{jobId}/outputs</c> listing.</summary>
public sealed record ExternalProviderOutput(
    string OutputId,
    ProviderOutputKind Kind,
    string? Role,
    string? Filename,
    string? ContentType,
    long? SizeBytes,
    string? Uri,
    string? UriScheme,
    string? ChecksumsJson,
    DateTimeOffset? RetentionExpiresAtUtc,
    int? Sequence = null);
