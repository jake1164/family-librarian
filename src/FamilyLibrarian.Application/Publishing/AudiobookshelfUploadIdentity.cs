using System.Buffers;
using System.Text;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>
/// Where an Audiobookshelf upload goes: which server, which library, which folder. Recorded on the delivery before the upload
/// is sent, so an uncertain upload is always looked for where it was actually sent, not where the settings point today.
/// </summary>
/// <param name="Destination">
/// The server address in a normalized, credential-free form (see <see cref="AudiobookshelfUploadPath.NormalizeDestination"/>).
/// </param>
public sealed record AudiobookshelfUploadTarget(string Destination, string LibraryId, string FolderId);

/// <summary>
/// What an upload was sent as: its <paramref name="Target"/> and the title and author it was sent under. Audiobookshelf stores an
/// upload at <c>&lt;folder&gt;/&lt;author&gt;/&lt;title&gt;</c>, so these three facts are the item's identity; the work's current
/// title and author, which can change, are not.
/// </summary>
public sealed record AudiobookshelfUploadIdentity(AudiobookshelfUploadTarget Target, string Title, string? Author);

public enum UploadedItemLookupKind
{
    /// <summary>Exactly one library item sits in this upload's folder, in this library and folder.</summary>
    Found,

    /// <summary>The whole library was read and nothing sits in this upload's folder (it may still be waiting for a scan).</summary>
    NotFound,

    /// <summary>More than one item, or one that is only nearly the right folder, so none can be called ours.</summary>
    Ambiguous,

    /// <summary>
    /// The evidence needed to tell cannot be had: the destination changed, the folder name cannot be worked out reliably, or
    /// the library listing is incomplete or lacks the fields that identify an item. Never means "not there".
    /// </summary>
    Undeterminable
}

/// <param name="ItemId">The Audiobookshelf item id; set only for <see cref="UploadedItemLookupKind.Found"/>.</param>
/// <param name="Detail">Why the answer is what it is, for the administrator; secret-free.</param>
public sealed record UploadedItemLookup(UploadedItemLookupKind Kind, string? ItemId, string Detail)
{
    public static UploadedItemLookup Found(string itemId) => new(UploadedItemLookupKind.Found, itemId, string.Empty);

    public static UploadedItemLookup NotFound() => new(UploadedItemLookupKind.NotFound, null, string.Empty);

    public static UploadedItemLookup Ambiguous(string detail) => new(UploadedItemLookupKind.Ambiguous, null, detail);

    public static UploadedItemLookup Undeterminable(string detail) => new(UploadedItemLookupKind.Undeterminable, null, detail);
}

/// <summary>
/// The folder Audiobookshelf stores an upload in, worked out from the title and author, and the rules for trusting that
/// prediction. Audiobookshelf documents the layout as <c>&lt;folder&gt;/&lt;author&gt;/&lt;title&gt;</c> and sanitizes each part
/// as a file name, replacing a colon with " - " and removing characters a path cannot hold. Only what is documented is predicted:
/// a name containing anything else that sanitizing may change is not guessed at, and the folder is then reported as
/// unpredictable so the delivery stays held instead of being matched loosely.
/// </summary>
public static class AudiobookshelfUploadPath
{
    /// <summary>Longer parts are shortened by Audiobookshelf, in a way that is not documented.</summary>
    private const int MaxPartLength = 100;

    private static readonly SearchValues<char> UnsafeCharacters = SearchValues.Create("/\\?<>*|\"\0");

    private static readonly string[] ReservedNames =
    [
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
    ];

    /// <summary>
    /// The folder paths (as segments) an upload of this title and author may be stored under, or null when they cannot be worked
    /// out reliably. More than one is returned only where Audiobookshelf's handling is documented loosely (see <paramref name="exact"/>).
    /// </summary>
    /// <param name="exact">
    /// False when the folder name depends on a documented replacement (a colon becomes " - ") whose exact spacing is not
    /// guaranteed, so a library that has no such folder still proves nothing about whether the upload landed.
    /// </param>
    public static IReadOnlyList<IReadOnlyList<string>>? TryPredict(string title, string? author, out bool exact)
    {
        exact = true;
        var paths = new List<IReadOnlyList<string>> { Array.Empty<string>() };
        if (!string.IsNullOrWhiteSpace(author))
        {
            if (!TryPredictPart(author, ref exact, out var authorVariants))
            {
                return null;
            }

            paths = [.. authorVariants.Select(variant => (IReadOnlyList<string>)[variant])];
        }

        if (!TryPredictPart(title, ref exact, out var titleVariants))
        {
            return null;
        }

        return [.. paths.SelectMany(path => titleVariants.Select(variant => (IReadOnlyList<string>)[.. path, variant]))];
    }

    /// <summary>
    /// The server address without credentials, query, fragment or trailing slash, so the same server compares equal however it
    /// was typed. Never keeps anything that could be a secret.
    /// </summary>
    public static string NormalizeDestination(string baseUrl)
    {
        var trimmed = baseUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var builder = new StringBuilder();
            builder.Append(uri.Scheme).Append("://").Append(uri.Host);
            if (!uri.IsDefaultPort)
            {
                builder.Append(':').Append(uri.Port);
            }

            builder.Append(uri.AbsolutePath.TrimEnd('/'));
            return builder.ToString();
        }

        return trimmed.TrimEnd('/');
    }

    private static bool TryPredictPart(string value, ref bool exact, out IReadOnlyList<string> variants)
    {
        variants = [];
        if (value.Length == 0 || value.Length > MaxPartLength || value != value.Trim() || value.StartsWith('.') || value.EndsWith('.'))
        {
            return false;
        }

        if (value.AsSpan().IndexOfAny(UnsafeCharacters) >= 0 || value.Any(char.IsControl))
        {
            return false;
        }

        var stem = value.Split('.')[0].Trim();
        if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (value.Contains(':'))
        {
            // Documented: a colon becomes " - " (sanitizeFilename's default colonReplacement). Whether the spaces around an
            // existing colon then collapse is not documented, so both spellings are accepted as the item, and an absent folder
            // is never taken as proof that nothing was uploaded.
            exact = false;
            var literal = value.Replace(":", " - ", StringComparison.Ordinal);
            var collapsed = string.Join(' ', literal.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            variants = literal == collapsed ? [literal] : [literal, collapsed];
            return true;
        }

        variants = [value];
        return true;
    }
}
