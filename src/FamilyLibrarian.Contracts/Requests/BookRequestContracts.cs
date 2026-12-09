namespace FamilyLibrarian.Contracts.Requests;

/// <summary>
/// Creates or joins a shared request for a canonical Work in one or both media types.
/// </summary>
/// <param name="Formats">"Ebook", "Audiobook", or both.</param>
/// <param name="ConfirmDuplicate">
/// Legacy confirmation flag. An exception also requires VersionKind and VersionDetails.
/// </param>
/// <param name="ConfirmOwned">
/// Legacy ownership confirmation flag. It cannot bypass required version details.
/// </param>
/// <param name="DeliveryTargetIds">
/// The caller's own, enabled Kindles to send the ebook to once ready, or
/// <see langword="null"/> for no delivery. Requires "Ebook" among <see cref="Formats"/>.
/// </param>
public sealed record CreateBookRequestRequest(
    Guid WorkId,
    IReadOnlyList<string> Formats,
    string? Note,
    bool ConfirmDuplicate,
    bool ConfirmOwned,
    string? VersionKind = null,
    string? VersionDetails = null,
    IReadOnlyList<Guid>? DeliveryTargetIds = null);

public sealed record ChangeBookRequestStatusRequest(
    string Status,
    string? Reason,
    uint? ExpectedVersion = null);

/// <param name="AvailableTransitions">
/// The status changes this user may make now. Presentation only — the host
/// re-checks every transition it is asked to perform.
/// </param>
public sealed record BookRequestResponse(
    Guid Id,
    Guid WorkId,
    string WorkTitle,
    IReadOnlyList<string> Authors,
    string? CoverUrl,
    string Status,
    string StatusDescription,
    bool IsActive,
    IReadOnlyList<BookRequestFormatResponse> Formats,
    string? Note,
    string? AdminNote,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset StatusChangedAtUtc,
    IReadOnlyList<string> AvailableTransitions,
    uint Version,
    int RequesterCount = 1,
    bool RequiresManualFulfillment = false,
    string? VersionKind = null,
    string? VersionDetails = null,
    IReadOnlyList<Guid>? DeliveryTargetIds = null,
    IReadOnlyList<KindleDeliveryResponse>? KindleDeliveries = null,
    NeedsReviewResponse? NeedsReview = null);

/// <summary>The viewer's own most recent delivery attempt to one Kindle for this request.</summary>
/// <param name="ConfirmationStatus">
/// "Unconfirmed", "Confirmed", or "ReportedMissing" -- only meaningful when
/// <paramref name="Status"/> is "Submitted" (KINDLE-7).
/// </param>
public sealed record KindleDeliveryResponse(
    Guid AttemptId,
    string Status,
    string? FailureReason,
    int AttemptNumber,
    string ConfirmationStatus = "Unconfirmed",
    string? KindleName = null,
    bool KindleDeleted = false);

/// <summary>
/// SELFSERV-1: present only for a "PreferenceAmbiguity" review -- the
/// requester (or an admin) can pick a candidate inline, or ask to keep
/// looking. "ProviderDisagreement"/"SecurityOrIdentityFailure" stay
/// admin-only and never populate this.
/// </summary>
public sealed record NeedsReviewResponse(
    string Category,
    IReadOnlyList<RequestReviewCandidateResponse> Candidates,
    string? Reason = null,
    string? QuestionKind = null,
    Guid? QuestionFormatId = null,
    bool CanAnswer = true,
    int WaitingForRequesterCount = 0,
    bool CanSavePreference = false);

/// <summary>
/// A requester-safe candidate label. Details contains neutral edition/release
/// facts only; it never exposes a provider identity, source URL, or opaque id.
/// </summary>
public sealed record RequestReviewCandidateResponse(
    Guid CandidateId, string Title, string? Author, string? Language, string? Details);

/// <param name="CandidateId">
/// Which offered candidate to acquire ("get it anyway"). Omit to decline
/// every candidate instead ("keep looking").
/// </param>
/// <param name="ExpectedVersion">
/// Optional optimistic-concurrency check, same convention as
/// <see cref="ChangeBookRequestStatusRequest.ExpectedVersion"/> -- guards
/// against two participants on a shared request resolving the same review
/// at once.
/// </param>
public sealed record ResolveNeedsReviewRequest(Guid? CandidateId, uint? ExpectedVersion = null, bool AlwaysAccept = false);

public sealed record BookRequestFormatResponse(
    Guid FormatId,
    string MediaType,
    string Status,
    string? ProgressCode = null,
    string? ProgressDescription = null,
    string? ExternalActionUri = null,
    FormatAttentionResponse? Attention = null);

/// <summary>
/// Administrator-only: who has to act on one requested format and why. Never present in a requester's response, where a
/// format carries only generic progress.
/// </summary>
/// <param name="State"><c>None</c>, <c>Administrator</c> or <c>Requester</c>. Only <c>Administrator</c> is counted.</param>
/// <param name="Reason">
/// For an administrator: <c>Approval</c>, <c>MatchReview</c>, <c>PublishingFailure</c> or <c>ReadinessAction</c>.
/// </param>
/// <param name="ActionableCandidateCount">Copies that could be approved now. The format is counted once however many.</param>
/// <param name="BlockedCandidateCount">Copies found that a source's policy blocks. They are never an approval.</param>
public sealed record FormatAttentionResponse(
    string Code,
    string State,
    string? Reason,
    string AdminText,
    string? Label,
    int ActionableCandidateCount,
    int BlockedCandidateCount,
    IReadOnlyList<string> SourceNames,
    IReadOnlyList<string> BlockedReasons,
    bool CanRetryWithdrawal = false);

/// <summary>Formats needing an administrator, split by why. Each affected format is counted once.</summary>
public sealed record AdminAttentionCountsResponse(
    int Total, int Approval, int MatchReview, int PublishingFailure, int ReadinessAction);

public sealed record BookRequestListResponse(
    IReadOnlyList<BookRequestResponse> Active,
    IReadOnlyList<BookRequestResponse> History);

public sealed record AdminBookRequestListResponse(
    IReadOnlyList<AdminBookRequestResponse> Requests);

/// <summary>Current host-local acquisition work, visible only to administrators.</summary>
public sealed record AdminActiveAcquisitionResponse(
    Guid RequestId,
    Guid RequestFormatId,
    string ProviderId,
    string ProviderDisplayName,
    string Stage,
    string? WorkTitle,
    long BytesReceived,
    long? TotalBytes,
    long? AverageBytesPerSecond,
    DateTimeOffset StartedAtUtc);

/// <summary>
/// Small, administrator-only attention summary for the persistent application
/// chrome and request-review surfaces. It deliberately contains no requester
/// identity or provider credentials.
/// </summary>
public sealed record AdminRequestAttentionResponse(
    AdminAttentionCountsResponse NeedsAttention,
    IReadOnlyList<AdminProviderIssueResponse> ProviderIssues,
    IReadOnlyList<AdminProviderInteractionAttentionResponse> WaitingProviderInteractions);

public sealed record AdminProviderIssueResponse(
    string ProviderId,
    string DisplayName,
    string Summary,
    DateTimeOffset OccurredAtUtc,
    string IssueKind);

/// <summary>
/// A durable provider acquisition job parked on an administrator (protocol
/// v2 §8). Deliberately smaller than <c>ProviderInteractionResponse</c> --
/// just enough to badge a request and link to the full interaction, not to
/// act on it from here.
/// </summary>
public sealed record AdminProviderInteractionAttentionResponse(
    Guid ProviderAcquisitionJobId,
    Guid RequestId,
    Guid RequestFormatId,
    string? WorkTitle,
    string ProviderId,
    string Type,
    string? Message,
    DateTimeOffset? ExpiresAtUtc,
    bool IsExpired,
    string? ClaimedByDisplayName,
    bool IsClaimedByCurrentUser);

public sealed record AdminBookRequestResponse(
    BookRequestResponse Request,
    string RequesterDisplayName,
    string RequesterEmail,
    IReadOnlyList<BookRequestStatusHistoryResponse> StatusHistory,
    IReadOnlyList<RequestParticipantResponse>? Participants = null,
    IReadOnlyList<AdminRequestReviewCandidateResponse>? ReviewCandidates = null,
    IReadOnlyList<AdminProviderJobProgressResponse>? ProviderJobs = null);

public sealed record AdminProviderJobProgressResponse(
    Guid RequestFormatId, string ProviderId, string? Phase, double? Percent, string? Message);

/// <summary>
/// Administrator-only evidence for a review candidate. <see cref="InspectionUri"/>
/// is an optional provider-declared browser page, never a download URL and never
/// returned from family request endpoints.
/// </summary>
public sealed record AdminRequestReviewCandidateResponse(
    Guid CandidateId,
    Guid RequestFormatId,
    string ProviderId,
    string ProviderResultId,
    string Title,
    string? Author,
    string? Language,
    string? Details,
    string? InspectionUri,
    string? ReleaseName = null,
    bool TitleIsRequestFallback = false,
    bool NamesRequestedWork = false,
    string? SourceSummary = null,
    bool InspectionRestricted = false);

/// <summary>
/// One raw result from an on-demand live search against a single
/// admin-registered external provider (debug tooling, ADMIN-DEBUG-1). This is
/// never persisted and never gates acquisition -- it exists so a librarian can
/// see what a provider actually returned, and whether the matcher accepted it,
/// without waiting on that provider's recheck schedule.
/// </summary>
public sealed record AdminProviderDebugCandidateResponse(
    string ProviderResultId,
    string Title,
    string? Author,
    string? Language,
    string? Format,
    long? SizeBytes,
    int? PublicationYear,
    string? Publisher,
    string? ReleaseName,
    string? MatchBasis,
    bool RequiresLanguageConfirmation,
    bool RequiresReleaseConfirmation,
    string? ReleaseConcern,
    string? InspectionUri,
    AdminCandidateIdentityEvidenceResponse? IdentityEvidence = null,
    AdminSemanticFindingResponse? SemanticFinding = null,
    bool InspectionRestricted = false);

public sealed record AdminSemanticClaimResponse(string Kind, string Stance, IReadOnlyList<string> EvidenceIds, string Note);

/// <summary>
/// A model's advisory opinion on one unsettled candidate, kept beside (never inside) the deterministic result. It never
/// changes the match, the ranking or any approval. <paramref name="Verdict"/> and the claims are present only when the
/// model gave a valid answer; otherwise <paramref name="Outcome"/> and <paramref name="FailureDetail"/> say what happened.
/// </summary>
public sealed record AdminSemanticFindingResponse(
    string Outcome,
    string? Verdict,
    IReadOnlyList<AdminSemanticClaimResponse> Claims,
    string? FailureDetail,
    string DeterministicDecision,
    string Model,
    bool IsCloud,
    DateTimeOffset CreatedAtUtc);

public sealed record AdminCandidateSeriesEvidenceResponse(
    string State, string Name, string? RequestedPosition, string? ReleasePosition);

/// <summary>
/// One stable, citable observation. <paramref name="Code"/> is the contract (a Domain-owned reason code);
/// <paramref name="Text"/> is advisory prose.
/// </summary>
public sealed record AdminCandidateEvidenceFindingResponse(string Id, string Code, string Polarity, string Text);

/// <summary>Safe bibliographic projection, available only in administrator diagnostics.</summary>
public sealed record AdminCandidateIdentityEvidenceResponse(
    string WorkIdentity, string AcquisitionSuitability, string RequestedTitle, string? RequestedAuthor,
    string TitleEvidence, string? MatchedTitlePhrase, string AuthorEvidence, string? DetectedAuthor,
    string LanguageEvidence, string? NormalizedRelease, IReadOnlyList<string> Tokens,
    IReadOnlyList<AdminCandidateSeriesEvidenceResponse> Series, IReadOnlyList<string> UnclassifiedTokens,
    IReadOnlyList<string> Contradictions, IReadOnlyList<string> Conditions, IReadOnlyList<string> Reasons,
    int? PartNumber, int? PartTotal,
    IReadOnlyList<AdminCandidateEvidenceFindingResponse>? Findings = null);

public sealed record RequestParticipantResponse(string DisplayName, string Email, string? Note, bool Withdrawn);

public sealed record BookRequestStatusHistoryResponse(
    string? FromStatus,
    string ToStatus,
    string? Reason,
    DateTimeOffset OccurredAtUtc);

public sealed record SetAdminBookRequestNoteRequest(string? Note, uint ExpectedVersion);

/// <param name="ProviderId">
/// A registered automatic direct-acquisition provider id, or <see langword="null"/>
/// to recheck against every registered automatic provider.
/// </param>
public sealed record RecheckNeedsReviewRequest(string? ProviderId);

public sealed record RecheckNeedsReviewResponse(int RequeuedCount);

/// <summary>
/// The 409 answer to a create that would overlap an outstanding request.
/// </summary>
public sealed record BookRequestDuplicateResponse(
    string Message,
    IReadOnlyList<string> OverlappingFormats,
    BookRequestResponse? ExistingRequest);

public sealed record BookRequestOwnedFormatResponse(
    string MediaType,
    string ProviderId,
    string? ExternalActionUri);

/// <summary>
/// The 409 answer to a create for a format already present in a linked
/// library (e.g. CWA/Audiobookshelf).
/// </summary>
public sealed record BookRequestOwnedResponse(
    string Message,
    IReadOnlyList<BookRequestOwnedFormatResponse> OwnedFormats);

/// <summary>
/// Unified 409 envelope for request creation: exactly one of
/// <see cref="Duplicate"/>, <see cref="Owned"/> or <see cref="Restriction"/> is
/// populated, selected by <see cref="Kind"/> ("Duplicate", "Owned" or "Restricted").
/// </summary>
public sealed record CreateBookRequestConflictResponse(
    string Kind,
    BookRequestDuplicateResponse? Duplicate,
    BookRequestOwnedResponse? Owned,
    Acquisition.AcquisitionRestrictionDto? Restriction = null);
