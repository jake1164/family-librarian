using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Domain.Security;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Read-only composition of the acquisition/security records: every
/// <see cref="MediaAssetAdminView"/> that needs attention or remains relevant
/// to security audit, paired with its latest <see cref="SecurityEvaluation"/>
/// if one has run yet.
/// </summary>
/// <remarks>
/// One evaluation lookup per asset rather than a single joined query — the
/// queue is expected to hold a handful of items at household scale, and this
/// keeps the query on each side simple rather than fighting EF Core's
/// correlated-subquery translation for a multi-child aggregate.
/// </remarks>
public sealed class MediaAssetQueueService(
    IAcquisitionRepository acquisition,
    ISecurityEvaluationRepository security,
    IArtifactEvidenceStore? artifactEvidence = null)
{
    public async Task<IReadOnlyList<MediaAssetQueueEntry>> ListAsync(CancellationToken cancellationToken, Guid? requestId = null)
    {
        var assets = await acquisition.ListActiveAsync(cancellationToken);
        if (requestId is { } id)
            assets = assets.Where(asset => asset.RequestId == id).ToArray();

        return await AddLatestEvaluationsAsync(assets, cancellationToken);
    }

    /// <summary>Recent file intake and scan activity, including assets that
    /// already progressed beyond the action queue.</summary>
    public async Task<IReadOnlyList<MediaAssetQueueEntry>> ListRecentAsync(
        int maximumCount,
        CancellationToken cancellationToken)
    {
        var assets = await acquisition.ListRecentAsync(maximumCount, cancellationToken);
        return await AddLatestEvaluationsAsync(assets, cancellationToken);
    }

    private async Task<IReadOnlyList<MediaAssetQueueEntry>> AddLatestEvaluationsAsync(
        IReadOnlyList<MediaAssetAdminView> assets,
        CancellationToken cancellationToken)
    {
        var evidence = artifactEvidence is null
            ? new Dictionary<Guid, IReadOnlyList<ArtifactEvidence>>()
            : await artifactEvidence.ListLatestAsync(assets.Select(asset => asset.AssetId).ToArray(), cancellationToken);
        var entries = new List<MediaAssetQueueEntry>(assets.Count);
        foreach (var asset in assets)
        {
            var evaluation = await security.FindLatestEvaluationAsync(asset.AssetId, cancellationToken);
            entries.Add(new MediaAssetQueueEntry(asset, evaluation, evidence.GetValueOrDefault(asset.AssetId)));
        }

        return entries;
    }
}

/// <param name="Evidence">Empty when no evidence was ever recorded for the asset (displayed as NotRecorded).</param>
public sealed record MediaAssetQueueEntry(
    MediaAssetAdminView Asset, SecurityEvaluation? LatestEvaluation, IReadOnlyList<ArtifactEvidence>? Evidence = null)
{
    public IReadOnlyList<ArtifactEvidence> Evidence { get; init; } = Evidence ?? [];
}
