using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Contracts.Publishing;
using FamilyLibrarian.Contracts.Requests;

namespace FamilyLibrarian.Contracts.Operations;

public sealed record AdminSourcesResponse(DateTimeOffset GeneratedAtUtc, IReadOnlyList<AdminSourceStatusResponse> Sources,
    DateTimeOffset? SearchCountsSinceUtc = null);

/// <summary>Administrator-only source activity. Availability is separate from current work.</summary>
public sealed record AdminSourceStatusResponse(
    string ProviderId, string DisplayName, string Availability, string Detail,
    IReadOnlyList<AdminSourceActivityResponse> Activities,
    DateTimeOffset? LastAttemptAtUtc, string? RecheckSchedule,
    string? LastOutcome = null, long DownloadsReceived = 0, long SearchesStarted = 0);

public sealed record AdminSourceActivityResponse(string Stage, int Count);

/// <summary>
/// Administrator-only operational snapshot. This is a read model over the
/// request, source, security, and publishing ledgers; it does not create a
/// separate background-job system or expose provider credentials.
/// </summary>
public sealed record AdminTasksResponse(
    DateTimeOffset GeneratedAtUtc,
    AdminTaskSummaryResponse Summary,
    IReadOnlyList<AdminBookRequestResponse> Requests,
    IReadOnlyList<AdminProviderTaskResponse> ProviderAttempts,
    IReadOnlyList<MediaAssetAdminResponse> SecurityActivity,
    IReadOnlyList<LibraryImportResponse> LibraryImports,
    IReadOnlyList<AudiobookshelfDeliveryResponse> Deliveries,
    IReadOnlyList<DeliveryAttemptResponse> KindleDeliveries,
    IReadOnlyList<DegradedSystemComponentResponse> PublishingIssues,
    IReadOnlyList<DegradedSystemComponentResponse>? SourceIssues = null);

public sealed record AdminTaskSummaryResponse(
    int ActiveRequests,
    AdminAttentionCountsResponse NeedsAttention,
    int SecurityAttention,
    int SourceAttention,
    int PublishingAttention);

/// <summary>One recent source lookup or download outcome, enriched only with
/// the request context an administrator needs to follow it.</summary>
public sealed record AdminProviderTaskResponse(
    Guid Id,
    Guid RequestId,
    string WorkTitle,
    string RequesterDisplayName,
    string MediaType,
    string ProviderId,
    string Outcome,
    string Summary,
    DateTimeOffset AttemptedAtUtc,
    DateTimeOffset? NextEligibleCheckAtUtc,
    string? DisplayOutcome = null);
