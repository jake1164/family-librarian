namespace FamilyLibrarian.Contracts.Providers;

public sealed record ExternalProviderResponse(
    Guid Id,
    string ProviderId,
    string DisplayName,
    string BaseUrl,
    bool IsEnabled,
    string RecheckSchedule,
    int AutomaticAttemptLimit,
    bool HasApiKey,
    string? ApiKeyHint,
    DateTimeOffset? ApiKeySetAtUtc,
    string? CachedProtocolVersion,
    string? CachedProviderVersion,
    string? CachedCapabilities,
    string? CachedInstanceId,
    bool InstanceReplacedSincePreviousTest,
    string? CachedHealthStatus,
    string? CachedSearchOperationStatus,
    string? CachedAcquireOperationStatus,
    string? CachedManagementUrl,
    string? CachedDocumentationUrl,
    DateTimeOffset? LastTestedAtUtc,
    bool? LastTestSucceeded,
    string? LastTestMessage,
    IReadOnlyList<ExternalProviderHealthIssueResponse> CachedHealthIssues,
    string ConfidenceLevel,
    string? EbookConfidenceLevel,
    string? AudiobookConfidenceLevel,
    bool ConfidenceReviewed,
    bool SupportsFallbackSearch = false,
    bool FallbackSearchEnabled = false,
    int InconclusiveSourceGraceMinutes = 60,
    DateTimeOffset? HistoryDoubtedAtUtc = null,
    string? HistoryDoubtNote = null);

/// <summary>
/// A provider-reported reason behind a degraded/unavailable result. Untrusted,
/// plain text: render as text only. Admin-only (this response is only served
/// to administrators).
/// </summary>
/// <param name="Operation"><c>search</c>, <c>acquire</c>, or <c>general</c>.</param>
public sealed record ExternalProviderHealthIssueResponse(string Operation, string? Code, string Message);

public sealed record CreateExternalProviderRequest(string ProviderId, string DisplayName, string BaseUrl);

public sealed record SetExternalProviderDetailsRequest(string DisplayName, string BaseUrl);

public sealed record SetExternalProviderEnabledRequest(bool Enabled);

/// <summary>What releasing every outstanding provider download did. See the admin route that returns it.</summary>
public sealed record ProviderJobReleaseResponse(int Cancelled, int Released, int Failed);

/// <summary>One of <c>Manual</c>, <c>Daily</c>, or <c>Weekly</c>.</summary>
public sealed record SetExternalProviderRecheckScheduleRequest(string RecheckSchedule);

/// <summary>
/// How many candidates unattended acquisition may download and fail to verify
/// for one requested format before it stops and waits for a librarian. Set to
/// 1 for a source with a limited download allowance.
/// </summary>
public sealed record SetExternalProviderAutomaticAttemptLimitRequest(int Limit);

/// <summary>
/// States whether this source's job history can be relied on. <c>Intact: false</c> after restoring the source from a backup;
/// <c>Intact: true</c> once the work since the snapshot has been reconciled. While doubted, a "no job exists" answer about a
/// lost request is not accepted as proof that the request never arrived.
/// </summary>
public sealed record SetExternalProviderHistoryContinuityRequest(bool Intact);

public sealed record SetExternalProviderFallbackSearchRequest(bool Enabled, int GraceMinutes);

public sealed record SetExternalProviderConfidenceLevelRequest(string Level, string? Ebook, string? Audiobook);

public sealed record SetExternalProviderApiKeyRequest(string ApiKey);

public sealed record ProviderBrowserNetworksRequest(string? Networks);

public sealed record ProviderBrowserLinkRule(Guid RegistrationId, bool Restricted, string? InspectionBase);

public sealed record ProviderBrowserLinkRulesResponse(string Networks, IReadOnlyList<ProviderBrowserLinkRule> Rules);
