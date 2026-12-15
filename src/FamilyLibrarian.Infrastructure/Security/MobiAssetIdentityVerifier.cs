using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Infrastructure.Security;

/// <summary>
/// Reads a MOBI / AZW / AZW3 / PRC file's embedded title, author and language and judges them with the same comparison as every
/// other ebook (<see cref="EbookMetadataIdentity"/>), so the file suffix never changes whether a copy is the requested book.
/// </summary>
public sealed class MobiAssetIdentityVerifier(
    IWorkLookup works, IBookMatcher bookMatcher, IBookRequestFulfillmentStore requestFulfillment) : IAssetIdentityVerifier
{
    private static readonly string[] Formats = [".mobi", ".azw", ".azw3", ".prc"];

    public string Id => "mobi-header-metadata";

    public bool Supports(MediaAsset asset) =>
        Formats.Contains(asset.Format, StringComparer.OrdinalIgnoreCase);

    public async Task<AssetIdentityVerificationResult> VerifyAsync(
        MediaAsset asset, Stream content, CancellationToken cancellationToken)
    {
        var expected = await works.FindAsync(asset.WorkId, cancellationToken);
        if (expected is null || string.IsNullOrWhiteSpace(expected.Title) || string.IsNullOrWhiteSpace(expected.PrimaryAuthor))
        {
            return AssetIdentityVerificationResult.Unmatched(
                Id, "The catalog entry for this book has no title or author on file to compare against.");
        }

        var metadata = await MobiMetadataReader.ReadAsync(content, cancellationToken);
        if (metadata is null)
        {
            return AssetIdentityVerificationResult.Unmatched(
                Id, "The file's embedded metadata could not be read safely -- it may be malformed or not a Kindle-format book.");
        }

        var terms = await AcceptedFormatTerms.FindAsync(requestFulfillment, asset.AssociatedRequestFormatId, cancellationToken);
        return EbookMetadataIdentity.Evaluate(Id, expected, metadata, terms, [], [], bookMatcher);
    }
}
