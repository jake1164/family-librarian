using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Providers;

/// <summary>Speaks the versioned external-provider HTTP protocol.</summary>
public interface IExternalProviderClient
{
    Task<ExternalProviderManifest> GetManifestAsync(
        string baseUrl, string? apiKey, CancellationToken cancellationToken);

    Task<ExternalProviderHealth> GetHealthAsync(
        string baseUrl, string? apiKey, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExternalProviderCandidate>> SearchAsync(
        string baseUrl, string? apiKey, ExternalProviderSearchRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Submits an acquire job, polls it to completion within a bounded
    /// timeout, and downloads the resulting artifact — or throws
    /// <see cref="HttpRequestException"/>/<see cref="TimeoutException"/> on
    /// failure. Cancelling <paramref name="cancellationToken"/> best-effort
    /// cancels the remote job too.
    /// </summary>
    /// <remarks>
    /// This is the protocol-version-1 call shape, kept as a convenience for
    /// existing callers. It does not use durable jobs, idempotency, or the
    /// generalized outputs model from protocol version 2
    /// (<c>docs/04-external-provider-http-protocol.md</c>) — those land with
    /// the durable-job/background-poller work. A v2-negotiated provider is
    /// still reachable through this method; the implementation just doesn't
    /// yet exercise v2's richer job lifecycle.
    /// </remarks>
    Task<ExternalProviderArtifact> AcquireAsync(
        string baseUrl, string? apiKey, string candidateReference, RequestMediaType mediaType,
        CancellationToken cancellationToken);

    /// <summary>
    /// Protocol v2 §8: submits <c>POST /acquire</c> and returns immediately
    /// with the job's initial representation — no polling loop inside this
    /// call. <paramref name="idempotencyKey"/> is sent as the
    /// <c>Idempotency-Key</c> header; a retried submission with the same key
    /// must resolve to the same logical job, never a duplicate.
    /// </summary>
    Task<ExternalProviderAcquireSubmission> SubmitAcquireAsync(
        string baseUrl, string? apiKey, ExternalAcquireRequest request, string idempotencyKey,
        CancellationToken cancellationToken);

    /// <summary>
    /// Optional <c>acquire-withdrawal</c> operation: <c>POST /acquire/withdraw</c> with the saved request's own
    /// <c>Idempotency-Key</c> and no body. It never creates a job. The provider returns the job that accepted the key, or
    /// closes the key (a delayed <c>POST /acquire</c> with it is then refused) and answers that no job was accepted. The
    /// caller must first verify the provider advertised the feature. Only a <c>204</c> or a <c>200</c> naming a job is an
    /// answer; any other status, an unreadable or misshapen body, a timeout or an unreachable provider throws
    /// <see cref="HttpRequestException"/>, <see cref="TimeoutException"/> or <see cref="ExternalProviderProtocolException"/>
    /// and concludes nothing.
    /// </summary>
    Task<ExternalProviderAcquireWithdrawal> WithdrawAcquireAsync(
        string baseUrl, string? apiKey, string idempotencyKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The provider does not support acquisition withdrawal.");

    /// <summary>One <c>GET /acquire/{jobId}</c> poll tick — the caller decides cadence from <see cref="ExternalProviderJobStatus.PollAfterSeconds"/>.</summary>
    Task<ExternalProviderJobStatus> GetAcquireStatusAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken);

    /// <summary><c>GET /acquire/{jobId}/outputs</c> — call once <c>state = completed</c>.</summary>
    Task<IReadOnlyList<ExternalProviderOutput>> ListOutputsAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken);

    /// <summary><c>GET /acquire/{jobId}/outputs/{outputId}</c> — not valid for a <c>uri</c>-kind output, which has no bytes to fetch.</summary>
    Task<ExternalProviderArtifact> GetOutputAsync(
        string baseUrl, string? apiKey, string jobId, string outputId,
        CancellationToken cancellationToken);

    /// <summary><c>POST /acquire/{jobId}/cancel</c> — try to stop active work; best-effort.</summary>
    Task CancelAcquireAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Optional <c>waiting-interaction-control</c> operation. The caller must
    /// first verify that the provider advertised that feature; defaulting to a
    /// failure keeps existing v1/v2 provider fakes and implementations
    /// backward compatible.
    /// </summary>
    Task<ExternalProviderJobStatus> StartInteractionAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The provider does not support interaction control.");

    /// <summary>Optional <c>waiting-interaction-control</c> fallback operation.</summary>
    Task<ExternalProviderJobStatus> UseAcquireFallbackAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The provider does not support interaction control.");

    /// <summary>
    /// Optional <c>approval-control</c> operation (§8c). Only an administrator's own action may reach this: never a
    /// background service, a chat tool or a message reply. The caller must first verify the provider advertised the
    /// feature. A definite refusal is returned; an unknown outcome throws
    /// <see cref="HttpRequestException"/> or <see cref="TaskCanceledException"/> and may have been applied.
    /// </summary>
    Task<ProviderApprovalResult> ApproveAcquireAsync(
        string baseUrl, string? apiKey, string jobId, ProviderApprovalRequest approval,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("The provider does not support approval control.");

    /// <summary>Optional <c>approval-control</c> operation: asks the provider to check again now. Same caller rules.</summary>
    Task<ProviderApprovalResult> CheckAcquireAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The provider does not support approval control.");

    /// <summary>
    /// Optional <c>account-readiness</c> operation (§8d): <c>GET /accounts</c>, which reads and changes nothing. The
    /// caller must first verify the provider advertised the feature. An unreachable provider or an unreadable answer
    /// throws <see cref="HttpRequestException"/>, <see cref="TaskCanceledException"/> or
    /// <see cref="ExternalProviderProtocolException"/>.
    /// </summary>
    Task<ProviderAccountList> GetAccountsAsync(string baseUrl, string? apiKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The provider does not report account information.");

    /// <summary><c>DELETE /acquire/{jobId}</c> — release retained resources; best-effort.</summary>
    Task DeleteAcquireAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken);

    /// <summary>Reports whether cleanup was acknowledged so the durable poller can retry it.</summary>
    async Task<bool> TryDeleteAcquireAsync(
        string baseUrl, string? apiKey, string jobId, CancellationToken cancellationToken)
    {
        await DeleteAcquireAsync(baseUrl, apiKey, jobId, cancellationToken);
        return true;
    }
}

/// <summary>
/// <c>mediaTypes</c>/<c>operations</c>/<c>features</c> per protocol v2
/// §4 — all open string lists; unrecognized values are simply carried
/// through, never rejected.
/// </summary>
public sealed record ProviderCapabilities(
    IReadOnlyList<string> MediaTypes,
    IReadOnlyList<string> Operations,
    IReadOnlyList<string> Features)
{
    public static readonly ProviderCapabilities Empty = new([], [], []);
}

public sealed record ExternalProviderManifest(
    IReadOnlyList<string> ProtocolVersions,
    string ProtocolVersion,
    string? InstanceId,
    string Id,
    string Name,
    string Version,
    ProviderCapabilities Capabilities,
    int? OutputRetentionSeconds,
    string? ManagementUrl,
    string? DocumentationUrl);

public enum ProviderHealthStatus
{
    Healthy,
    Degraded,
    Unhealthy
}

public enum ProviderOperationalStatus
{
    Available,
    Degraded,
    Unavailable
}

/// <summary>Protocol v2 §5's structured health body, with the search/acquire operations split.</summary>
public sealed record ExternalProviderHealth(
    ProviderHealthStatus Status,
    ProviderOperationalStatus Search,
    ProviderOperationalStatus Acquire,
    IReadOnlyList<ProviderHealthIssue>? Issues = null)
{
    /// <summary>
    /// The provider's optional, already-sanitized reasons for a non-available
    /// result (protocol v2 §5 <c>issues</c>); empty when it reported none.
    /// </summary>
    public IReadOnlyList<ProviderHealthIssue> ReportedIssues => Issues ?? [];

    public static readonly ExternalProviderHealth Unreachable =
        new(ProviderHealthStatus.Unhealthy, ProviderOperationalStatus.Unavailable, ProviderOperationalStatus.Unavailable);

    /// <summary>True when the provider is not reporting itself fully unhealthy — the old v1 binary signal.</summary>
    public bool IsHealthy => Status != ProviderHealthStatus.Unhealthy;

    /// <summary>
    /// True when this provider can currently do the two things Family
    /// Librarian actually depends on it for. Protocol v2 §5: "Family
    /// Librarian treats operations as the more specific signal when [status
    /// and operations] disagree" — so this looks at <see cref="Search"/>/
    /// <see cref="Acquire"/>, not the coarse <see cref="Status"/> alone. A
    /// provider can legitimately report <c>status: degraded</c> while both
    /// operations are still <c>available</c> (e.g. elevated latency) — that
    /// is still fully operational. Prefer this over <see cref="IsHealthy"/>
    /// for any decision that gates an actual search or acquire attempt;
    /// <see cref="IsHealthy"/> alone is too loose for that (a provider can be
    /// merely "not unhealthy" while unable to search or acquire anything).
    /// </summary>
    public bool IsFullyOperational =>
        Search != ProviderOperationalStatus.Unavailable && Acquire != ProviderOperationalStatus.Unavailable;
}

/// <summary>
/// Search results that are not the whole answer: the source said so, has more pages that were not read, or sent no result
/// list at all. Whatever is in it is still usable; it just never proves that a source has nothing.
/// </summary>
public sealed class PartialSearchResults<T>(IList<T> results) : System.Collections.ObjectModel.ReadOnlyCollection<T>(results);

/// <summary>Protocol v2 §6's <c>POST /search</c> request body.</summary>
/// <param name="AdministratorInitiated">
/// True only when an administrator explicitly asked for this search. Everything automatic, and everything a requester
/// can trigger, leaves it false, and false is never sent.
/// </param>
/// <param name="Fallback">
/// True only when searching the sources a provider reserves for use after normal options (§6). It may be set only for a
/// provider that advertises <c>fallback-search</c>: any other provider would ignore it and run an ordinary search.
/// </param>
public sealed record ExternalProviderSearchRequest(
    Guid RequestId,
    RequestMediaType MediaType,
    ExternalProviderWorkEvidence Work,
    ExternalProviderEditionEvidence? Edition = null,
    ExternalProviderSearchConstraints? Constraints = null,
    ExternalProviderSearchPagination? Pagination = null,
    bool AdministratorInitiated = false,
    bool Fallback = false);

/// <summary>
/// Protocol v2 §6/§7 candidate evidence — a provider supplies this, Family
/// Librarian decides identity from it (never the reverse). <see cref="Title"/>/
/// <see cref="Author"/>/<see cref="Format"/>/<see cref="SizeBytes"/> are
/// convenience projections of <see cref="Work"/>/<see cref="Release"/> for
/// callers that only need the simple case (e.g. <c>ExternalProviderMatchVerifier</c>'s
/// title/author corroboration) — they do not carry independent information.
/// </summary>
public sealed record ExternalProviderCandidate(
    string ProviderReference,
    ExternalProviderWorkEvidence Work,
    ExternalProviderEditionEvidence? Edition = null,
    ExternalProviderReleaseEvidence? Release = null,
    string? CandidateRevision = null,
    string? AcquireToken = null,
    string? ExtensionsJson = null,
    Uri? InspectionUri = null,
    string? SourceSummary = null,
    ProviderCandidateAcquisition? Acquisition = null)
{
    public string Title => Work.Title;

    public string? Author => Work.Authors.Count > 0 ? Work.Authors[0].Name : null;

    public string? Format => Release?.Format;

    public long? SizeBytes => Release?.SizeBytes;

    /// <summary>
    /// Convenience for a provider (or test double) with nothing richer than
    /// the old flat title/author/format/size shape to offer — a simple
    /// provider is never forced to populate work/edition/release evidence
    /// it doesn't have (protocol v2 Rule 7).
    /// </summary>
    public static ExternalProviderCandidate FromSimple(
        string providerReference, string title, string? author, string? format, long? sizeBytes) =>
        new(
            providerReference,
            new ExternalProviderWorkEvidence(
                title, null, author is null ? [] : [new BookAuthor(author, "author")], [], []),
            Release: format is null && sizeBytes is null
                ? null
                : new ExternalProviderReleaseEvidence(null, format, sizeBytes, null, null, null, null, null, [], null));
}

public sealed record ExternalProviderArtifact(Stream Content, string Filename);
