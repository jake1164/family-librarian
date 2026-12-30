
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Domain.Providers;

/// <summary>
/// An administrator-registered out-of-process provider, reached over the
/// versioned external-provider HTTP protocol.
/// </summary>
/// <remarks>
/// Unlike <c>ProviderRegistry</c>'s hardcoded allowlist — deliberately closed,
/// so no configuration or request body can introduce a new provider — this is
/// a multi-row table by design: an external provider only exists because an
/// administrator explicitly registered one. The manifest-derived <c>Cached*</c> fields (protocol version,
/// capabilities, instance id) come only from the provider's
/// own <c>/manifest</c> response at registration/Test Connection time; they
/// are never admin-typed, since the provider is the one declaring what it
/// needs. <see cref="CachedHealthStatus"/>/<see cref="CachedSearchOperationStatus"/>/
/// <see cref="CachedAcquireOperationStatus"/> are the exception: per
/// docs/04-external-provider-http-protocol.md §5, <c>/health</c> is called
/// both at Test Connection and periodically by Family Librarian's own
/// independent background poll (<c>ExternalProviderHealthPollService</c>),
/// deliberately decoupled from <see cref="RecheckSchedule"/> — that field
/// governs candidate-lookup cadence only, never whether the provider itself
/// gets probed for reachability (see <see cref="RecordHealthCheck"/>), so
/// those three fields — and
/// <see cref="LastTestedAtUtc"/>/<see cref="LastTestSucceeded"/>/
/// <see cref="LastTestMessage"/> alongside them — reflect whichever probe ran
/// most recently, not only an admin's explicit click.
/// </remarks>
public sealed class ExternalProvider
{
    private ExternalProvider()
    {
    }

    public ExternalProvider(string providerId, string displayName, string baseUrl, DateTimeOffset createdAtUtc)
    {
        ProviderId = RequireText(providerId, nameof(providerId)).ToLowerInvariant();
        DisplayName = RequireText(displayName, nameof(displayName));
        BaseUrl = RequireText(baseUrl, nameof(baseUrl));
        IsEnabled = false;
        RecheckSchedule = DefaultRecheckSchedule;
        AutomaticAttemptLimit = DefaultAutomaticAttemptLimit;
        ConfidenceReviewedAtUtc = createdAtUtc;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    /// <summary>Admin-chosen, unique, stable slug — this is the <c>providerId</c> the rest of the app addresses it by.</summary>
    public string ProviderId { get; private set; } = null!;

    public string DisplayName { get; private set; } = null!;

    public string BaseUrl { get; private set; } = null!;

    public bool IsEnabled { get; private set; }

    /// <summary>The recheck cadence a newly registered provider starts with: a source that found nothing is asked again daily.</summary>
    public const ProviderRecheckSchedule DefaultRecheckSchedule = ProviderRecheckSchedule.Daily;

    /// <summary>
    /// Administrator-controlled retry cadence for discovery. Which candidates are then downloaded without a person is
    /// decided by the effective confidence level. Every download still passes security and content validation.
    /// </summary>
    public ProviderRecheckSchedule RecheckSchedule { get; private set; }

    /// <summary>The attempt budget a newly registered provider starts with.</summary>
    public const int DefaultAutomaticAttemptLimit = 3;

    public const int MinimumAutomaticAttemptLimit = 1;

    public const int MaximumAutomaticAttemptLimit = 10;

    /// <summary>
    /// How many distinct candidates unattended acquisition may download and
    /// fail to verify for one requested format before the request stops and
    /// waits for a librarian (PROVIDER-7).
    /// </summary>
    /// <remarks>
    /// The honest bound on a retry loop that spends real downloads. Family
    /// Librarian deliberately does not model a provider's own quota: protocol
    /// v2 §8 makes a provider's subscription/quota path its own business and
    /// instructs it to keep a job queued rather than report a quota failure,
    /// so FL cannot see a remaining allowance and must not pretend to. An
    /// administrator who knows a source is metered sets this to
    /// <see cref="MinimumAutomaticAttemptLimit"/>, which spends one download
    /// and then reviews.
    /// <para>
    /// A candidate a *requester* set aside via "keep looking" is not an
    /// attempt and never consumes this budget — see
    /// <c>DeclinedCandidateReason</c>.
    /// </para>
    /// </remarks>
    public int AutomaticAttemptLimit { get; private set; } = DefaultAutomaticAttemptLimit;

    public const int DefaultInconclusiveSourceGraceMinutes = 60;
    public const int MinimumInconclusiveSourceGraceMinutes = 0;
    public const int MaximumInconclusiveSourceGraceMinutes = 10_080;

    /// <summary>
    /// An administrator allows this source to be asked, for an actual request that normal sources could not fill, for
    /// the copies it reserves for that (docs/04 §6). Off until chosen. Finding a copy never downloads it.
    /// </summary>
    public bool FallbackSearchEnabled { get; private set; }

    /// <summary>
    /// When an administrator last made this source possible to search for restricted copies again: turning the search on,
    /// or switching the source back on. Any answer it gave earlier is older than that and is searched again. Null for a
    /// source never changed since this was recorded.
    /// </summary>
    public DateTimeOffset? FallbackSearchEnabledAtUtc { get; private set; }

    /// <summary>
    /// How long that search waits for normal sources that are still inconclusive: unavailable, failing, still
    /// downloading or not yet asked. Counted from when the request entered the queue; 0 does not wait for them. It is
    /// not a delay before every supervised search: one runs at once when the normal sources have nothing left to try,
    /// when none is configured, or when an administrator asks.
    /// </summary>
    public int InconclusiveSourceGraceMinutes { get; private set; } = DefaultInconclusiveSourceGraceMinutes;

    public void SetFallbackSearch(bool enabled, int graceMinutes, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        if (graceMinutes is < MinimumInconclusiveSourceGraceMinutes or > MaximumInconclusiveSourceGraceMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(graceMinutes),
                $"The grace period must be between {MinimumInconclusiveSourceGraceMinutes} and {MaximumInconclusiveSourceGraceMinutes} minutes.");
        }

        if (enabled && !FallbackSearchEnabled)
        {
            FallbackSearchEnabledAtUtc = updatedAtUtc;
        }

        FallbackSearchEnabled = enabled;
        InconclusiveSourceGraceMinutes = graceMinutes;
        Touch(actorUserId, updatedAtUtc);
    }

    public ProviderConfidenceLevel ConfidenceLevel { get; private set; } = ProviderConfidenceLevel.Strict;

    public ProviderConfidenceLevel? EbookConfidenceLevel { get; private set; }

    public ProviderConfidenceLevel? AudiobookConfidenceLevel { get; private set; }

    public DateTimeOffset? ConfidenceReviewedAtUtc { get; private set; }

    public ProviderConfidenceLevel EffectiveConfidence(RequestMediaType mediaType) => mediaType switch
    {
        RequestMediaType.Ebook => EbookConfidenceLevel ?? ConfidenceLevel,
        RequestMediaType.Audiobook => AudiobookConfidenceLevel ?? ConfidenceLevel,
        _ => throw new ArgumentOutOfRangeException(nameof(mediaType))
    };

    public void SetConfidenceLevels(ProviderConfidenceLevel level, ProviderConfidenceLevel? ebook,
        ProviderConfidenceLevel? audiobook, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        if (!Enum.IsDefined(level)) throw new ArgumentOutOfRangeException(nameof(level));
        if (ebook is { } ebookLevel && !Enum.IsDefined(ebookLevel)) throw new ArgumentOutOfRangeException(nameof(ebook));
        if (audiobook is { } audioLevel && !Enum.IsDefined(audioLevel)) throw new ArgumentOutOfRangeException(nameof(audiobook));
        ConfidenceLevel = level;
        EbookConfidenceLevel = ebook;
        AudiobookConfidenceLevel = audiobook;
        ConfidenceReviewedAtUtc = updatedAtUtc;
        Touch(actorUserId, updatedAtUtc);
    }

    public string? ProtectedApiKey { get; private set; }

    public int ApiKeyFormatVersion { get; private set; }

    public string? ApiKeyHint { get; private set; }

    public DateTimeOffset? ApiKeySetAtUtc { get; private set; }

    public string? CachedProtocolVersion { get; private set; }

    /// <summary>The provider's own release version as declared by its manifest; informational only.</summary>
    public string? CachedProviderVersion { get; private set; }

    /// <summary>Comma-separated, as declared by the provider's own manifest.</summary>
    public string? CachedCapabilities { get; private set; }

    /// <summary>
    /// This deployed instance's own identity, as declared by its manifest
    /// (protocol v2 §4/§20) — distinct from <see cref="ProviderId"/>, which
    /// identifies the provider software, not this specific running copy of
    /// it. <c>null</c> when the provider never declares one (tolerated) or
    /// hasn't been successfully tested yet.
    /// </summary>
    public string? CachedInstanceId { get; private set; }

    /// <summary>
    /// True once a successful test observes an <see cref="CachedInstanceId"/>
    /// different from the previous successful test's — a container/instance
    /// swap mid-job is exactly the signal protocol v2 §20's provider-replacement
    /// detection needs. Reset to false whenever the instance id matches (or
    /// is newly recorded for the first time).
    /// </summary>
    public bool InstanceReplacedSincePreviousTest { get; private set; }

    /// <summary>
    /// Coarse overall health from the provider's last successful test, per
    /// protocol v2 §5 — one of <c>Healthy</c>/<c>Degraded</c>/<c>Unhealthy</c>.
    /// A raw string, like <see cref="CachedCapabilities"/>: the wire
    /// vocabulary is Application/Infrastructure's concern to parse, not
    /// Domain's to model as its own enum.
    /// </summary>
    public string? CachedHealthStatus { get; private set; }

    /// <summary>One of <c>Available</c>/<c>Degraded</c>/<c>Unavailable</c>.</summary>
    public string? CachedSearchOperationStatus { get; private set; }

    /// <summary>One of <c>Available</c>/<c>Degraded</c>/<c>Unavailable</c>.</summary>
    public string? CachedAcquireOperationStatus { get; private set; }

    /// <summary>
    /// The provider's own explanation of a non-available result, from the
    /// optional protocol v2 §5 <c>issues</c> array. Replaced wholesale by every
    /// probe, so it is empty whenever the latest probe reported none and a
    /// stale reason never outlives the condition it described.
    /// </summary>
    public IReadOnlyList<ProviderHealthIssue> CachedHealthIssues { get; private set; } = [];

    public string? CachedManagementUrl { get; private set; }

    public string? CachedDocumentationUrl { get; private set; }

    public DateTimeOffset? LastTestedAtUtc { get; private set; }

    public bool? LastTestSucceeded { get; private set; }

    public string? LastTestMessage { get; private set; }

    public Guid? UpdatedByUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    /// <summary>
    /// When an administrator removed this source while downloads or alerts still referred to it. The row stays so that
    /// history keeps its name and its link rules; the source itself is off, has no key and is not offered anywhere.
    /// </summary>
    public DateTimeOffset? ArchivedAtUtc { get; private set; }

    public bool IsArchived => ArchivedAtUtc is not null;

    public bool HasApiKey => !string.IsNullOrEmpty(ProtectedApiKey);

    /// <summary>Retires the source: switched off, its key deleted, kept only as history.</summary>
    public void Archive(Guid? actorUserId, DateTimeOffset archivedAtUtc)
    {
        SetEnabled(false, actorUserId, archivedAtUtc);
        ClearApiKey(actorUserId, archivedAtUtc);
        FallbackSearchEnabled = false;
        ArchivedAtUtc = archivedAtUtc;
    }

    /// <summary>
    /// Registers an archived source again under its old id, so its history continues. Everything else starts as it does
    /// for a new source: switched off, no key, default settings, and nothing assumed about what now answers.
    /// </summary>
    public void Restore(string displayName, string baseUrl, Guid? actorUserId, DateTimeOffset restoredAtUtc)
    {
        if (!IsArchived)
        {
            throw new InvalidOperationException("Only an archived source can be registered again.");
        }

        SetDetails(displayName, baseUrl, actorUserId, restoredAtUtc);
        ArchivedAtUtc = null;
        RecheckSchedule = DefaultRecheckSchedule;
        AutomaticAttemptLimit = DefaultAutomaticAttemptLimit;
        InconclusiveSourceGraceMinutes = DefaultInconclusiveSourceGraceMinutes;
        ConfidenceLevel = ProviderConfidenceLevel.Strict;
        EbookConfidenceLevel = null;
        AudiobookConfidenceLevel = null;
        ConfidenceReviewedAtUtc = restoredAtUtc;
        CachedProtocolVersion = null;
        CachedProviderVersion = null;
        CachedCapabilities = null;
        CachedInstanceId = null;
        InstanceReplacedSincePreviousTest = false;
        CachedManagementUrl = null;
        CachedDocumentationUrl = null;
    }

    public void SetEnabled(bool isEnabled, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        if (isEnabled && IsArchived)
        {
            throw new InvalidOperationException("An archived source cannot be switched on.");
        }

        // Switching a source back on can make it eligible for restricted searches again, which makes any answer it gave
        // before it was switched off a stale one.
        if (isEnabled && !IsEnabled)
        {
            FallbackSearchEnabledAtUtc = updatedAtUtc;
        }

        // A source that is switched off is not checked, so what the last check found stops being true of it. What it
        // declared about itself (version, capabilities) is kept, for jobs it already holds.
        if (!isEnabled)
        {
            LastTestedAtUtc = null;
            LastTestSucceeded = null;
            LastTestMessage = null;
            CachedHealthStatus = null;
            CachedSearchOperationStatus = null;
            CachedAcquireOperationStatus = null;
            CachedHealthIssues = [];
        }

        IsEnabled = isEnabled;
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetRecheckSchedule(
        ProviderRecheckSchedule schedule,
        Guid? actorUserId,
        DateTimeOffset updatedAtUtc)
    {
        RecheckSchedule = schedule;
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetAutomaticAttemptLimit(int limit, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        if (limit is < MinimumAutomaticAttemptLimit or > MaximumAutomaticAttemptLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limit), limit,
                $"The automatic attempt limit must be between {MinimumAutomaticAttemptLimit} and {MaximumAutomaticAttemptLimit}.");
        }

        AutomaticAttemptLimit = limit;
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetDetails(string displayName, string baseUrl, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        DisplayName = RequireText(displayName, nameof(displayName));
        BaseUrl = RequireText(baseUrl, nameof(baseUrl));
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void SetApiKey(
        string protectedValue, int formatVersion, string? hint, Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            throw new ArgumentException("A protected value is required.", nameof(protectedValue));
        }

        ProtectedApiKey = protectedValue;
        ApiKeyFormatVersion = formatVersion;
        ApiKeyHint = hint;
        ApiKeySetAtUtc = updatedAtUtc;
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void ClearApiKey(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        ProtectedApiKey = null;
        ApiKeyFormatVersion = 0;
        ApiKeyHint = null;
        ApiKeySetAtUtc = null;
        ResetTestResult();
        Touch(actorUserId, updatedAtUtc);
    }

    public void RecordTestResult(
        bool succeeded,
        string? message,
        string? protocolVersion,
        string? capabilities,
        Guid? actorUserId,
        DateTimeOffset testedAtUtc,
        string? instanceId = null,
        string? healthStatus = null,
        string? searchOperationStatus = null,
        string? acquireOperationStatus = null,
        string? managementUrl = null,
        string? documentationUrl = null,
        bool manifestReached = false,
        IReadOnlyList<ProviderHealthIssue>? healthIssues = null,
        string? providerVersion = null)
    {
        LastTestedAtUtc = testedAtUtc;
        LastTestSucceeded = succeeded;
        LastTestMessage = Truncate(message, 512);

        // Deliberately gated on manifestReached, not succeeded: succeeded
        // reflects whether /health came back fully operational, but a
        // degraded/unhealthy result is still a real, freshly observed
        // response that the Test Connection UI's health/search/acquire
        // chips must reflect -- otherwise they keep showing whatever the
        // previous (possibly healthy) test cached while the banner text
        // above them, built from the same probe, already reports the
        // degradation.
        if (manifestReached)
        {
            CachedProtocolVersion = protocolVersion;
            CachedProviderVersion = Truncate(providerVersion, 64);
            CachedCapabilities = capabilities;
            CachedHealthStatus = healthStatus;
            CachedSearchOperationStatus = searchOperationStatus;
            CachedAcquireOperationStatus = acquireOperationStatus;
            CachedHealthIssues = healthIssues ?? [];
            CachedManagementUrl = managementUrl;
            CachedDocumentationUrl = documentationUrl;

            // A previously-observed instance id that changes to a different
            // (non-empty) one is exactly the container-replacement signal
            // protocol v2 §20 asks for. A provider that has never declared
            // one, or declares the same one again, is not a replacement.
            InstanceReplacedSincePreviousTest =
                !string.IsNullOrWhiteSpace(CachedInstanceId) &&
                !string.IsNullOrWhiteSpace(instanceId) &&
                !string.Equals(CachedInstanceId, instanceId, StringComparison.Ordinal);
            CachedInstanceId = instanceId ?? CachedInstanceId;
        }

        Touch(actorUserId, testedAtUtc);
    }

    /// <summary>
    /// Records a live <c>/health</c> probe made outside an admin's "Test
    /// Connection" click — <c>ExternalProviderHealthPollService</c>'s own
    /// independent background probe, on a fixed interval for every enabled
    /// provider regardless of <see cref="RecheckSchedule"/> (docs/04 §5).
    /// Deliberately narrower than <see cref="RecordTestResult"/>:
    /// a probe never calls <c>/manifest</c>, so this must not touch protocol
    /// version, capabilities, or instance id — those stay
    /// exactly what the last real Test Connection observed. Also does not
    /// call <see cref="Touch"/>: <see cref="UpdatedByUserId"/>/
    /// <see cref="UpdatedAtUtc"/> record an administrator's own edits, and an
    /// unattended background probe is not one.
    /// </summary>
    public void RecordHealthCheck(
        bool succeeded,
        string? message,
        string? healthStatus,
        string? searchOperationStatus,
        string? acquireOperationStatus,
        DateTimeOffset checkedAtUtc,
        IReadOnlyList<ProviderHealthIssue>? healthIssues = null)
    {
        LastTestedAtUtc = checkedAtUtc;
        LastTestSucceeded = succeeded;
        LastTestMessage = Truncate(message, 512);
        CachedHealthStatus = healthStatus;
        CachedSearchOperationStatus = searchOperationStatus;
        CachedAcquireOperationStatus = acquireOperationStatus;
        CachedHealthIssues = healthIssues ?? [];
    }

    /// <summary>
    /// Refreshes the provider's self-declared release version from a manifest read
    /// outside Test Connection (the periodic health probe). A blank value is ignored
    /// so a manifest that omits <c>version</c> never erases one already known.
    /// </summary>
    public void RecordProviderVersion(string? providerVersion)
    {
        if (!string.IsNullOrWhiteSpace(providerVersion))
        {
            CachedProviderVersion = Truncate(providerVersion, 64);
        }
    }

    private void ResetTestResult()
    {
        LastTestedAtUtc = null;
        LastTestSucceeded = null;
        LastTestMessage = null;
    }

    private void Touch(Guid? actorUserId, DateTimeOffset updatedAtUtc)
    {
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = updatedAtUtc;
    }

    private static string RequireText(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A value is required.", parameterName);
        }

        return value.Trim();
    }

    private static string? Truncate(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= maxLength ? value : value[..maxLength];
}
