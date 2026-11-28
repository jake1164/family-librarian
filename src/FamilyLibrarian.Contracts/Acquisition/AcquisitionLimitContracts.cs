namespace FamilyLibrarian.Contracts.Acquisition;

/// <param name="Unlimited">No limit. It is always this flag, never a special value of <paramref name="Limit"/>.</param>
/// <param name="Limit">Ignored when unlimited; zero means nothing new is allowed.</param>
/// <param name="Period">"Daily", "Weekly" or "Monthly".</param>
public sealed record AcquisitionQuotaDto(bool Unlimited, int Limit, string Period);

public sealed record AcquisitionCapacityLimitDto(bool Unlimited, int Limit);

public sealed record AcquisitionLimitValuesDto(
    AcquisitionQuotaDto GlobalQuota,
    AcquisitionCapacityLimitDto GlobalOutstanding,
    int MaxConcurrentWorkflows,
    AcquisitionQuotaDto UserQuota,
    AcquisitionCapacityLimitDto UserOutstanding);

public sealed record AcquisitionLimitBoundsDto(int MaxQuota, int MaxOutstanding, int MinConcurrency, int MaxConcurrency);

public sealed record AcquisitionLimitSettingsResponse(
    AcquisitionLimitValuesDto Values,
    AcquisitionLimitValuesDto FactoryDefaults,
    bool IsCustomized,
    string TimeZoneId,
    string DefaultTimeZoneId,
    bool AcceptNewRequests,
    bool ProcessQueue,
    AcquisitionLimitBoundsDto Bounds);

public sealed record UpdateAcquisitionLimitsRequest(AcquisitionLimitValuesDto Values, string TimeZoneId);

public sealed record SetAcquisitionControlRequest(bool Enabled);

/// <summary>Administrator-only household totals. Counts are requested formats (an ebook and an audiobook are two).</summary>
public sealed record AcquisitionCapacityResponse(
    AcquisitionQuotaDto GlobalQuota,
    int GlobalQuotaUsed,
    int? GlobalQuotaRemaining,
    DateTimeOffset GlobalQuotaResetsAtUtc,
    AcquisitionCapacityLimitDto GlobalOutstanding,
    int GlobalOutstandingUsed,
    int AwaitingSource,
    int Actionable,
    int Queued,
    int NeedsReview,
    int UnresolvedFailures,
    int ActiveWorkflows,
    int MaxConcurrentWorkflows,
    bool AcceptNewRequests,
    bool ProcessQueue,
    string TimeZoneId,
    IReadOnlyList<string> RequestRestrictions,
    IReadOnlyList<string> WorkflowRestrictions);

/// <param name="QuotaMode">"Inherit", "Custom" or "Unlimited".</param>
/// <param name="OutstandingMode">"Inherit", "Custom" or "Unlimited".</param>
public sealed record AccountAllowanceDto(
    string QuotaMode, int QuotaLimit, string QuotaPeriod, string OutstandingMode, int OutstandingLimit);

public sealed record AccountAllowanceResponse(
    Guid UserId,
    AccountAllowanceDto Configured,
    AcquisitionQuotaDto EffectiveQuota,
    bool QuotaInherited,
    AcquisitionCapacityLimitDto EffectiveOutstanding,
    bool OutstandingInherited);

public sealed record AccountAllowanceListResponse(IReadOnlyList<AccountAllowanceResponse> Accounts);

/// <summary>The caller's own allowance. It carries nothing about the household or other accounts.</summary>
public sealed record MyAcquisitionAllowanceResponse(
    AcquisitionQuotaDto Quota,
    int QuotaUsed,
    int? QuotaRemaining,
    DateTimeOffset QuotaResetsAtUtc,
    AcquisitionCapacityLimitDto Outstanding,
    int OutstandingUsed,
    int? OutstandingRemaining,
    int AwaitingSource,
    string TimeZoneId,
    AcquisitionRestrictionDto? Restriction);

/// <param name="Code">
/// "NewRequestsPaused", "UserQuota", "GlobalQuota", "UserOutstanding" or "GlobalOutstanding".
/// </param>
public sealed record AcquisitionRestrictionDto(string Code, string Message, DateTimeOffset? ResetsAtUtc);
