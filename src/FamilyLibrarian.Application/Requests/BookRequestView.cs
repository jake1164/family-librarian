using FamilyLibrarian.Domain.Delivery;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Requests;

/// <summary>
/// A request together with the Work facts needed to display it.
/// </summary>
/// <remarks>
/// A read model rather than the entity: My Requests needs a title and authors
/// per row, and loading the full catalog graph for each request to get them
/// would be wasteful.
/// </remarks>
public sealed record BookRequestView(
    Guid Id,
    Guid WorkId,
    string WorkTitle,
    IReadOnlyList<string> Authors,
    string? CoverUrl,
    RequestStatus Status,
    IReadOnlyList<RequestFormatView> Formats,
    string? RequesterNote,
    string? AdminNote,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset StatusChangedAtUtc,
    uint Version,
    int RequesterCount = 1,
    bool RequiresManualFulfillment = false,
    string? VersionKind = null,
    string? VersionDetails = null,
    IReadOnlyList<Guid>? DeliveryTargetIds = null,
    IReadOnlyList<RequestKindleDeliveryView>? KindleDeliveries = null,
    RequestNeedsReviewView? NeedsReview = null,
    bool IsResolvedReport = false)
{
    public bool IsActive => RequestStatusTransitions.IsActive(Status);
}

/// <summary>
/// SELFSERV-1: present only for a <see cref="RequestReviewCategory.PreferenceAmbiguity"/>
/// review -- <see cref="RequestReviewCategory.ProviderDisagreement"/> and
/// <see cref="RequestReviewCategory.SecurityOrIdentityFailure"/> stay
/// admin-only and unchanged, so they never populate this view.
/// </summary>
public sealed record RequestNeedsReviewView(
    RequestReviewCategory Category,
    IReadOnlyList<RequestReviewCandidateView> Candidates,
    string? Reason = null,
    AcquisitionQuestionKind? QuestionKind = null,
    Guid? QuestionFormatId = null,
    DateTimeOffset? QuestionAskedAtUtc = null,
    bool CanAnswer = true,
    int WaitingForRequesterCount = 0,
    bool CanSavePreference = false);

public sealed record RequestReviewCandidateView(
    Guid CandidateId, string Title, string? Author, string? Language, string? Details);

public sealed record RequestFormatView(
    Guid Id,
    RequestMediaType MediaType,
    RequestFormatStatus Status,
    RequestFormatProgressView? Progress = null,
    Uri? ExternalActionUri = null,
    FormatAttentionView? Attention = null);

/// <summary>
/// The viewer's own most recent delivery attempt to one Kindle for this request --
/// independent of <see cref="RequestFormatProgressView"/>, which describes
/// library/publishing progress, not user-device delivery. See beta plan §33.
/// </summary>
public sealed record RequestKindleDeliveryView(
    Guid AttemptId,
    DeliveryAttemptStatus Status,
    string? FailureReason,
    int AttemptNumber,
    DeliveryConfirmationStatus ConfirmationStatus = DeliveryConfirmationStatus.Unconfirmed,
    string? KindleName = null,
    bool KindleDeleted = false);

/// <summary>
/// The administrator-only request read model. Requester identity and the status
/// timeline stay out of <see cref="BookRequestView"/> because My Requests is
/// intentionally private to its owner.
/// </summary>
public sealed record AdminBookRequestView(
    BookRequestView Request,
    string RequesterDisplayName,
    string RequesterEmail,
    IReadOnlyList<RequestStatusHistoryView> StatusHistory,
    IReadOnlyList<RequestParticipantView>? Participants = null,
    IReadOnlyList<AdminRequestReviewCandidateView>? ReviewCandidates = null,
    IReadOnlyList<AdminProviderJobProgressView>? ProviderJobs = null);

/// <summary>Provider diagnostics are returned only through administrator request views.</summary>
public sealed record AdminProviderJobProgressView(
    Guid RequestFormatId, string ProviderId, string? Phase, double? Percent, string? Message);

/// <summary>Administrative candidate evidence, including source inspection only available to a librarian.</summary>
public sealed record AdminRequestReviewCandidateView(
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
    string? SourceSummary = null,
    DateTimeOffset? CreatedAtUtc = null);

public sealed record RequestParticipantView(string DisplayName, string Email, string? Note, bool Withdrawn);

public sealed record RequestStatusHistoryView(
    RequestStatus? FromStatus,
    RequestStatus ToStatus,
    string? Reason,
    DateTimeOffset OccurredAtUtc);
