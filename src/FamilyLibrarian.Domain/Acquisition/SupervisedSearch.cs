namespace FamilyLibrarian.Domain.Acquisition;

/// <summary>
/// One source's search for copies it reserves for use after normal options (docs/04 §6), for one requested format in
/// one request cycle. It is how a completed search is never repeated automatically, and where what it found waits for
/// an administrator. Deliberately separate from <see cref="ProviderAttempt"/>: the same source can also be a normal
/// source, and its normal schedule and "nothing found" evidence must not be disturbed by this.
/// </summary>
public sealed class SupervisedSearch
{
    public const int MaximumRetries = 3;
    public const int MaximumErrorLength = 512;

    private SupervisedSearch()
    {
    }

    public SupervisedSearch(
        Guid requestId, Guid requestFormatId, Guid externalProviderId, string providerId,
        DateTimeOffset cycleStartedAtUtc, DateTimeOffset createdAtUtc)
    {
        if (requestId == Guid.Empty || requestFormatId == Guid.Empty || externalProviderId == Guid.Empty)
        {
            throw new ArgumentException("A request, format and provider are required.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        RequestId = requestId;
        RequestFormatId = requestFormatId;
        ExternalProviderId = externalProviderId;
        ProviderId = providerId;
        CycleStartedAtUtc = cycleStartedAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid RequestId { get; private set; }

    public Guid RequestFormatId { get; private set; }

    public Guid ExternalProviderId { get; private set; }

    public string ProviderId { get; private set; } = string.Empty;

    /// <summary>When the request last entered the acquisition queue from outside it; a new cycle searches again.</summary>
    public DateTimeOffset CycleStartedAtUtc { get; private set; }

    /// <summary>When a search last answered completely, or null if none has.</summary>
    public DateTimeOffset? CompletedAtUtc { get; private set; }

    /// <summary>The provider's search configuration when the most recent lookup began.</summary>
    public DateTimeOffset? SearchedSourceEnabledAtUtc { get; private set; }

    /// <summary>Failures since the last complete answer.</summary>
    public int FailedAttempts { get; private set; }

    /// <summary>When an automatic retry is due; null when none is.</summary>
    public DateTimeOffset? NextAttemptAtUtc { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>What the last complete answer offered, for administrators only.</summary>
    public string CandidatesJson { get; private set; } = "[]";

    public int CandidateCount { get; private set; }

    /// <summary>
    /// When an administrator said not to wait for what this search found, so an ordinary copy may download. Null until
    /// then; a new request cycle searches afresh and starts without it.
    /// </summary>
    public DateTimeOffset? ReleasedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    /// <summary>Whether an automatic pass should search now. A complete answer is never repeated automatically.</summary>
    public bool IsDue(DateTimeOffset atUtc) =>
        CompletedAtUtc is null &&
        (FailedAttempts == 0 || NextAttemptAtUtc is { } next && next <= atUtc);

    public void Complete(string candidatesJson, int candidateCount, DateTimeOffset atUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatesJson);
        ArgumentOutOfRangeException.ThrowIfNegative(candidateCount);
        CandidatesJson = candidatesJson;
        CandidateCount = candidateCount;
        CompletedAtUtc = atUtc;
        FailedAttempts = 0;
        NextAttemptAtUtc = null;
        LastError = null;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>
    /// Whether the source became searchable again after this record was last settled, so what it holds may no longer be
    /// true. A record being retried after a failure was settled when it last changed.
    /// </summary>
    public bool IsStale(DateTimeOffset? sourceSearchableSinceUtc) =>
        sourceSearchableSinceUtc is { } since && (SearchedSourceEnabledAtUtc ?? CompletedAtUtc ?? UpdatedAtUtc) < since;

    public void RecordSearchConfiguration(DateTimeOffset? sourceSearchableSinceUtc) =>
        SearchedSourceEnabledAtUtc = sourceSearchableSinceUtc ?? DateTimeOffset.UnixEpoch;

    /// <summary>
    /// Begins a new search in the same record. What it offered stays readable until the new answer replaces it, and an
    /// administrator's release of the format stays in force; only the search state starts again.
    /// </summary>
    public void Restart(DateTimeOffset atUtc)
    {
        CompletedAtUtc = null;
        FailedAttempts = 0;
        NextAttemptAtUtc = null;
        LastError = null;
        UpdatedAtUtc = atUtc;
    }

    public void ReleaseHold(DateTimeOffset atUtc)
    {
        ReleasedAtUtc ??= atUtc;
        UpdatedAtUtc = atUtc;
    }

    public void Fail(string error, TimeSpan retryAfter, DateTimeOffset atUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        FailedAttempts++;
        NextAttemptAtUtc = CompletedAtUtc is null && FailedAttempts <= MaximumRetries ? atUtc + retryAfter : null;
        LastError = error.Length <= MaximumErrorLength ? error : error[..MaximumErrorLength];
        UpdatedAtUtc = atUtc;
    }
}
