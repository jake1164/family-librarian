namespace FamilyLibrarian.Domain.Acquisition;

/// <summary>
/// One entry of a provider's own append-only record of a job's approvals and what followed (docs/04 §8c), kept so the
/// history of an approval survives whatever happens to the job and shows approvals made in the provider's own
/// interface. The provider's words are stored as given, only limited in length; nothing here is interpreted.
/// </summary>
public sealed class ProviderJobEventRecord
{
    public const int MaximumEventIdLength = 128;
    public const int MaximumShortLength = 64;
    public const int MaximumTextLength = 500;
    public const int MaximumWarningsLength = 2_600;

    private ProviderJobEventRecord()
    {
    }

    public ProviderJobEventRecord(
        Guid providerAcquisitionJobId, Guid requestId, Guid requestFormatId, string providerId, string providerEventId,
        DateTimeOffset occurredAtUtc, string type, string? origin, string? actionId, bool? allowsCost,
        bool? acknowledged, string? shownCostState, string? shownCostSummary, string? observedCostState,
        string? observedCostSummary, IReadOnlyList<string> warnings, string? message, DateTimeOffset recordedAtUtc,
        DateTimeOffset? observedCostAtUtc = null)
    {
        if (providerAcquisitionJobId == Guid.Empty || requestId == Guid.Empty || requestFormatId == Guid.Empty)
        {
            throw new ArgumentException("A job, request and format are required.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(providerEventId);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ProviderAcquisitionJobId = providerAcquisitionJobId;
        RequestId = requestId;
        RequestFormatId = requestFormatId;
        ProviderId = Limit(providerId, MaximumEventIdLength)!;
        ProviderEventId = Limit(providerEventId, MaximumEventIdLength)!;
        OccurredAtUtc = occurredAtUtc;
        Type = Limit(type, MaximumShortLength)!;
        Origin = Limit(origin, MaximumShortLength);
        ActionId = Limit(actionId, MaximumShortLength);
        AllowsCost = allowsCost;
        Acknowledged = acknowledged;
        ShownCostState = Limit(shownCostState, MaximumShortLength);
        ShownCostSummary = Limit(shownCostSummary, MaximumTextLength);
        ObservedCostState = Limit(observedCostState, MaximumShortLength);
        ObservedCostSummary = Limit(observedCostSummary, MaximumTextLength);
        ObservedCostAtUtc = observedCostAtUtc;
        WarningsText = warnings.Count == 0 ? null : Limit(string.Join('\n', warnings), MaximumWarningsLength);
        Message = Limit(message, MaximumTextLength);
        RecordedAtUtc = recordedAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    /// <summary>The job the event belongs to. Not a foreign key: the history outlives the job row.</summary>
    public Guid ProviderAcquisitionJobId { get; private set; }

    public Guid RequestId { get; private set; }

    public Guid RequestFormatId { get; private set; }

    public string ProviderId { get; private set; } = string.Empty;

    /// <summary>The provider's own identifier for the event; the same event is never recorded twice.</summary>
    public string ProviderEventId { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAtUtc { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public string? Origin { get; private set; }

    public string? ActionId { get; private set; }

    public bool? AllowsCost { get; private set; }

    public bool? Acknowledged { get; private set; }

    /// <summary>What was shown to the person who chose, as the provider stated it.</summary>
    public string? ShownCostState { get; private set; }

    public string? ShownCostSummary { get; private set; }

    public string? ObservedCostState { get; private set; }

    public string? ObservedCostSummary { get; private set; }

    /// <summary>When the provider says that cost was read, which is not when the check was attempted.</summary>
    public DateTimeOffset? ObservedCostAtUtc { get; private set; }

    /// <summary>The warnings shown with the choice, one per line.</summary>
    public string? WarningsText { get; private set; }

    public string? Message { get; private set; }

    public DateTimeOffset RecordedAtUtc { get; private set; }

    public IReadOnlyList<string> Warnings =>
        WarningsText is null ? [] : WarningsText.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string? Limit(string? value, int length) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= length ? value : value[..length];
}
