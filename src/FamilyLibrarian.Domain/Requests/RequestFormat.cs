namespace FamilyLibrarian.Domain.Requests;

/// <summary>
/// One requested media type on a <see cref="BookRequest"/>.
/// </summary>
/// <remarks>
/// Formats are rows rather than a flags enum because acquisition, security, and
/// delivery eventually resolve one format at a time, and a flags column cannot
/// carry per-format state or its own history.
/// </remarks>
public sealed class RequestFormat
{
    private RequestFormat()
    {
    }

    internal RequestFormat(
        Guid requestId,
        RequestMediaType mediaType,
        DateTimeOffset createdAtUtc)
    {
        RequestId = requestId;
        MediaType = mediaType;
        Status = RequestFormatStatus.Requested;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid RequestId { get; private set; }

    public BookRequest Request { get; private set; } = null!;

    public RequestMediaType MediaType { get; private set; }

    public RequestFormatStatus Status { get; private set; }

    /// <summary>When the delivered copy was last looked at for a better one (A6-UPGRADE-1 U-2); null if never.</summary>
    public DateTimeOffset? UpgradeScannedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public uint Version { get; private set; }

    /// <summary>
    /// Non-null once the requester (or an admin) explicitly accepted a
    /// <see cref="RequestReviewCandidate"/> for this format ("get
    /// it anyway"). Downstream identity/destination verification for this
    /// specific format must compare declared languages to this choice, normalizing aliases.
    /// It never authorizes another language.
    /// </summary>
    public string? AcceptedLanguage { get; private set; }

    public AcquisitionQuestionKind? AcceptedVariantKind { get; private set; }
    public string? AcceptedVariantDetail { get; private set; }

    internal void AcceptVariant(AcquisitionQuestionKind kind, string detail)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        AcceptedVariantKind = kind;
        AcceptedVariantDetail = detail[..Math.Min(detail.Length, 256)];
    }

    /// <summary>
    /// Non-null while the last complete search of every source found nothing eligible for this format. The request stays
    /// open and is still rechecked, but the format does not use outstanding capacity until a source turns up.
    /// </summary>
    public DateTimeOffset? AwaitingSourceSinceUtc { get; private set; }

    /// <summary>
    /// Non-null while an acquisition, verification or transfer failure of this format has not been resolved. Such a format
    /// keeps using outstanding capacity: it can never be classified as awaiting a source.
    /// </summary>
    public DateTimeOffset? AcquisitionFailedAtUtc { get; private set; }

    /// <summary>Records that a complete search found no eligible source. The caller proves the search was complete.</summary>
    public void MarkAwaitingSource(DateTimeOffset atUtc)
    {
        if (Status != RequestFormatStatus.Requested || AwaitingSourceSinceUtc is not null || AcquisitionFailedAtUtc is not null)
        {
            return;
        }

        AwaitingSourceSinceUtc = atUtc;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>
    /// Takes the format back into outstanding work. The caller has already admitted it against the outstanding limits,
    /// or is an explicit administrator action.
    /// </summary>
    public void ResumeAcquisition(DateTimeOffset atUtc)
    {
        if (AwaitingSourceSinceUtc is null)
        {
            return;
        }

        AwaitingSourceSinceUtc = null;
        UpdatedAtUtc = atUtc;
    }

    public void MarkAcquisitionFailed(DateTimeOffset atUtc)
    {
        if (Status != RequestFormatStatus.Requested)
        {
            return;
        }

        AwaitingSourceSinceUtc = null;
        AcquisitionFailedAtUtc = atUtc;
        UpdatedAtUtc = atUtc;
    }

    /// <summary>A person returned the request to the queue, which resolves the earlier failure.</summary>
    internal void ClearAcquisitionFailure() => AcquisitionFailedAtUtc = null;

    internal void SetStatus(RequestFormatStatus status, DateTimeOffset atUtc)
    {
        if (status != RequestFormatStatus.Requested)
        {
            AwaitingSourceSinceUtc = null;
            AcquisitionFailedAtUtc = null;
        }

        if (Status == status)
        {
            return;
        }

        Status = status;
        UpdatedAtUtc = atUtc;
    }

    internal void AcceptLanguage(string? language) => AcceptedLanguage = language;
}
