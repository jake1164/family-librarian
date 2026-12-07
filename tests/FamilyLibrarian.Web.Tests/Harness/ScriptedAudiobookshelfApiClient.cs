using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;

namespace FamilyLibrarian.Web.Tests.Harness;

/// <summary>
/// An Audiobookshelf stand-in whose answers a test sets between requests: what an upload returns, how long it takes, and
/// what the exact-upload-folder lookup finds. No network call ever happens.
/// </summary>
internal sealed class ScriptedAudiobookshelfApiClient : IAudiobookshelfApiClient
{
    private int _uploadCount;

    public AudiobookshelfUploadResult UploadResult { get; set; } = new(true, $"li_test_{Guid.NewGuid():N}", null);

    public TimeSpan UploadDelay { get; set; }

    public BookMatchResult UploadedItem { get; set; } = BookMatchResult.NoMatchResult;

    public CandidateBook? RecoveryItem { get; set; }

    public List<AudiobookshelfUploadTarget> RecoveryTargets { get; } = [];

    public Task<CandidateBook?> FindRecoveryItemAsync(
        AudiobookshelfUploadTarget target, string itemId, CancellationToken cancellationToken)
    {
        RecoveryTargets.Add(target);
        return Task.FromResult(RecoveryItem?.ExternalId == itemId ? RecoveryItem : null);
    }

    public int UploadCount => Volatile.Read(ref _uploadCount);

    /// <summary>Where uploads go according to the "current settings": what the host tests configure through the API.</summary>
    public AudiobookshelfUploadTarget? Target { get; set; } = new("https://abs.example.test", "lib-1", "folder-1");

    /// <summary>Every identity the library was searched for.</summary>
    public List<AudiobookshelfUploadIdentity> LookupIdentities { get; } = [];

    /// <summary>Every identity an upload was sent under.</summary>
    public List<AudiobookshelfUploadIdentity> UploadIdentities { get; } = [];

    public Task<BookMatchResult> FindExistingItemIdAsync(
        string title, string? author, CancellationToken cancellationToken, string? acceptedLanguage = null) =>
        Task.FromResult(BookMatchResult.NoMatchResult);

    public Task<AudiobookshelfUploadTarget?> GetUploadTargetAsync(CancellationToken cancellationToken) => Task.FromResult(Target);

    public Task<UploadedItemLookup> FindUploadedItemAsync(AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken)
    {
        LookupIdentities.Add(identity);
        if (Target?.Destination != identity.Target.Destination)
        {
            return Task.FromResult(UploadedItemLookup.Undeterminable("The server address changed after the upload was sent."));
        }

        return Task.FromResult(UploadedItem.Decision switch
        {
            BookMatchDecision.Match => UploadedItemLookup.Found(UploadedItem.MatchedId!),
            BookMatchDecision.Ambiguous => UploadedItemLookup.Ambiguous("two items"),
            _ => UploadedItemLookup.NotFound()
        });
    }

    public Task<AudiobookshelfUploadResult> UploadToTargetAsync(
        Stream content, string filename, AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken)
    {
        if (identity.Target != Target)
        {
            return Task.FromResult(new AudiobookshelfUploadResult(false, null, "The Audiobookshelf destination changed before the upload was sent."));
        }

        UploadIdentities.Add(identity);
        return UploadAsync(content, filename, identity.Title, identity.Author, cancellationToken);
    }

    public Task<AudiobookshelfUploadResult> UploadBundleToTargetAsync(
        IReadOnlyList<(Stream Content, string Filename)> tracks, AudiobookshelfUploadIdentity identity, CancellationToken cancellationToken)
    {
        if (identity.Target != Target)
        {
            return Task.FromResult(new AudiobookshelfUploadResult(false, null, "The Audiobookshelf destination changed before the upload was sent."));
        }

        UploadIdentities.Add(identity);
        return UploadBundleAsync(tracks, identity.Title, identity.Author, cancellationToken);
    }

    public async Task<AudiobookshelfUploadResult> UploadAsync(
        Stream content, string filename, string title, string? author, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _uploadCount);
        if (UploadDelay > TimeSpan.Zero)
        {
            await Task.Delay(UploadDelay, cancellationToken);
        }

        return UploadResult;
    }

    public Task<AudiobookshelfUploadResult> UploadBundleAsync(
        IReadOnlyList<(Stream Content, string Filename)> tracks,
        string title,
        string? author,
        CancellationToken cancellationToken) =>
        UploadAsync(Stream.Null, "bundle", title, author, cancellationToken);
}
