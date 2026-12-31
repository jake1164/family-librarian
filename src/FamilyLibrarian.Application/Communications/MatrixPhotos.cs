using System.Text.RegularExpressions;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Domain.Communications;

namespace FamilyLibrarian.Application.Communications;

/// <summary>
/// A checked <c>mxc://</c> address. The sender writes it, so both parts are held to the characters the Matrix specification allows
/// before either becomes part of a URL on the homeserver.
/// </summary>
public sealed partial record MatrixMediaUri
{
    private MatrixMediaUri(string serverName, string mediaId) => (ServerName, MediaId) = (serverName, mediaId);

    public string ServerName { get; }

    public string MediaId { get; }

    public static MatrixMediaUri? TryParse(string? value) =>
        value is not null && Pattern().Match(value) is { Success: true } match
            ? new MatrixMediaUri(match.Groups["server"].Value, match.Groups["media"].Value)
            : null;

    [GeneratedRegex(
        @"\Amxc://(?<server>(?:[A-Za-z0-9][A-Za-z0-9.-]{0,229}|\[[0-9A-Fa-f:.]{2,45}\])(?::[0-9]{1,5})?)/(?<media>[A-Za-z0-9_-]{1,255})\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>A picture sent into the room. <see cref="Uri"/> is null when the address was missing or malformed.</summary>
public sealed record MatrixInboundImage(MatrixMediaUri? Uri);

/// <summary>Fetches a photo at a size a cover can be read from.</summary>
public static class MatrixPhotoFetcher
{
    /// <summary>
    /// Longest side at which small cover lettering is still readable. Homeservers only promise copies up to 800x600, so a smaller
    /// one means the original is worth fetching.
    /// </summary>
    private const int ReadableSide = 1_000;

    /// <summary>
    /// The homeserver's scaled copy first, since a phone's original is often over the limits; the original when the copy is missing
    /// or small. Null when neither could be fetched. The bytes are unchecked: the identification service decides whether to use them.
    /// </summary>
    public static async Task<byte[]?> FetchAsync(
        IMatrixClient client, MatrixSettings settings, string accessToken, MatrixInboundImage image, CancellationToken cancellationToken)
    {
        if (image.Uri is not { } uri) return null;

        var scaled = await client.DownloadImageAsync(settings, accessToken, uri, scaled: true, cancellationToken);
        var check = CoverImageInspector.Inspect(scaled, declaredMimeType: null);
        if (check.IsValid && Math.Max(check.Width, check.Height) >= ReadableSide) return scaled;

        var original = await client.DownloadImageAsync(settings, accessToken, uri, scaled: false, cancellationToken);
        return check.IsValid && !CoverImageInspector.Inspect(original, declaredMimeType: null).IsValid ? scaled : original ?? scaled;
    }
}
