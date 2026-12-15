namespace FamilyLibrarian.Domain.Acquisition;

/// <summary>
/// The allowed <see cref="MediaAsset"/> storage-state transitions.
/// </summary>
/// <remarks>
/// M9 only ever creates an asset in <see cref="MediaAssetStorageState.Quarantine"/>
/// and has no caller that moves it further: that is the concrete mechanism
/// behind "cannot be made available or delivered before M10's security
/// decision." The transition method and matrix exist so M10 can enforce them
/// without another migration, not so M9 can use them.
/// </remarks>
public static class MediaAssetStorageTransitions
{
    public const MediaAssetStorageState InitialState = MediaAssetStorageState.Quarantine;

    private static readonly Dictionary<MediaAssetStorageState, MediaAssetStorageState[]> Allowed = new()
    {
        [MediaAssetStorageState.Quarantine] =
        [
            MediaAssetStorageState.Processing,
            MediaAssetStorageState.Rejected,
            MediaAssetStorageState.Destroyed
        ],
        [MediaAssetStorageState.Processing] =
        [
            MediaAssetStorageState.Trusted,
            MediaAssetStorageState.Rejected,
            MediaAssetStorageState.Unmatched,
            MediaAssetStorageState.Destroyed,
            // A transient scan/validator error re-queues rather than condemning
            // the asset outright.
            MediaAssetStorageState.Quarantine
        ],
        // Archived once the destination confirms it. Destroyed when it will never be delivered (for example the leftover of a stopped
        // upgrade): the system cleans up after itself instead of leaving files for an administrator to find.
        [MediaAssetStorageState.Trusted] = [MediaAssetStorageState.Archived, MediaAssetStorageState.Destroyed],
        [MediaAssetStorageState.Unmatched] =
        [
            // An administrator may retry deterministic identity verification
            // after correcting catalog metadata or verifier behavior. The
            // asset must return through Processing, where normal approval
            // rules verify it again before publishing.
            MediaAssetStorageState.Processing,
            MediaAssetStorageState.Rejected,
            MediaAssetStorageState.Destroyed
        ],
        [MediaAssetStorageState.Rejected] = [MediaAssetStorageState.Destroyed],
        // A delivered copy an administrator found to be the wrong book is taken out of the library and no longer counts as delivered.
        [MediaAssetStorageState.Archived] = [MediaAssetStorageState.Destroyed]
        // Destroyed is terminal.
    };

    public static bool IsAllowed(MediaAssetStorageState from, MediaAssetStorageState to) =>
        Allowed.TryGetValue(from, out var targets) && Array.IndexOf(targets, to) >= 0;
}

public sealed class InvalidMediaAssetStorageTransitionException(
    MediaAssetStorageState from,
    MediaAssetStorageState to)
    : InvalidOperationException($"A media asset cannot move from {from} to {to}.")
{
    public MediaAssetStorageState From { get; } = from;

    public MediaAssetStorageState To { get; } = to;
}
