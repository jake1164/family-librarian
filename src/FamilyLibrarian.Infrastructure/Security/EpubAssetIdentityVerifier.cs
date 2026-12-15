using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Infrastructure.Security;

/// <summary>
/// Reads an EPUB package's Dublin Core title and creator without extracting any
/// file, then requires both to match the Work being fulfilled.
/// </summary>
/// <remarks>
/// This is deliberately conservative: missing, malformed, or slightly
/// different metadata is held as unmatched rather than guessed into a request.
/// ZIP entry sizes and XML parsing are bounded independently of
/// <see cref="EpubValidator"/>, because an identity verifier handles the same
/// untrusted input and must remain safe if its invocation order changes.
/// </remarks>
public sealed class EpubAssetIdentityVerifier(
    IWorkLookup works, IBookMatcher bookMatcher, IBookRequestFulfillmentStore requestFulfillment) : IAssetIdentityVerifier
{
    private const long MaxMetadataEntryBytes = 1024 * 1024;
    private const int MaxEntryCount = 10_000;

    public string Id => "epub-package-metadata";

    public bool Supports(MediaAsset asset) =>
        string.Equals(asset.Format, ".epub", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(asset.Format, ".kepub", StringComparison.OrdinalIgnoreCase);

    public async Task<AssetIdentityVerificationResult> VerifyAsync(
        MediaAsset asset,
        Stream content,
        CancellationToken cancellationToken)
    {
        var expected = await works.FindAsync(asset.WorkId, cancellationToken);
        if (expected is null || string.IsNullOrWhiteSpace(expected.Title) ||
            string.IsNullOrWhiteSpace(expected.PrimaryAuthor))
        {
            return AssetIdentityVerificationResult.Unmatched(
                Id, "The catalog entry for this book has no title or author on file to compare against.");
        }

        try
        {
            using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > MaxEntryCount)
            {
                return AssetIdentityVerificationResult.Unmatched(
                    Id, "The EPUB contains an unusually large number of internal files, so it was not opened for comparison.");
            }

            var container = archive.GetEntry("META-INF/container.xml");
            if (container is null || container.Length > MaxMetadataEntryBytes)
            {
                return AssetIdentityVerificationResult.Unmatched(
                    Id, "The EPUB's container manifest (META-INF/container.xml) is missing or unusually large.");
            }

            var rootfilePath = await ReadRootfilePathAsync(container, cancellationToken);
            if (string.IsNullOrWhiteSpace(rootfilePath) || IsUnsafeArchivePath(rootfilePath))
            {
                return AssetIdentityVerificationResult.Unmatched(
                    Id, "The EPUB's container manifest did not point to a readable package file.");
            }

            var package = archive.GetEntry(rootfilePath);
            if (package is null || package.Length > MaxMetadataEntryBytes)
            {
                return AssetIdentityVerificationResult.Unmatched(
                    Id, "The EPUB's package file (content.opf) is missing or unusually large.");
            }

            var (titles, creators, languages) = await ReadPackageMetadataAsync(package, cancellationToken);
            var terms = await AcceptedFormatTerms.FindAsync(requestFulfillment, asset.AssociatedRequestFormatId, cancellationToken);
            var expectedTitles = new[] { expected.Title }
                .Concat(expected.AlternateTitles ?? [])
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            // Completeness cues are inspected best-effort and can never change the outcome (M1-3b).
            return EbookMetadataIdentity.Evaluate(Id, expected, new EbookMetadata(titles, creators, languages), terms,
                EpubCompletenessInspector.Inspect(archive, rootfilePath, expectedTitles),
                EpubProfileInspector.Inspect(archive, rootfilePath), bookMatcher);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or XmlException)
        {
            return AssetIdentityVerificationResult.Unmatched(
                Id, "The EPUB's metadata could not be read safely -- it may be malformed.");
        }
    }

    private static async Task<string?> ReadRootfilePathAsync(
        ZipArchiveEntry container,
        CancellationToken cancellationToken)
    {
        var document = await ReadXmlAsync(container, cancellationToken);
        return document.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "rootfile")
            ?.Attribute("full-path")
            ?.Value
            .Trim();
    }

    private static async Task<(IReadOnlyList<string> Titles, IReadOnlyList<string> Creators, IReadOnlyList<string> Languages)>
        ReadPackageMetadataAsync(ZipArchiveEntry package, CancellationToken cancellationToken)
    {
        var document = await ReadXmlAsync(package, cancellationToken);
        return (
            document.Descendants()
                .Where(element => element.Name.LocalName == "title")
                .Select(element => element.Value.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToArray(),
            document.Descendants()
                .Where(element => element.Name.LocalName == "creator")
                .Select(element => element.Value.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToArray(),
            document.Descendants()
                .Where(element => element.Name.LocalName == "language")
                .Select(element => element.Value.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToArray());
    }

    private static async Task<XDocument> ReadXmlAsync(
        ZipArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        await using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxMetadataEntryBytes
        });
        return await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
    }

    private static bool IsUnsafeArchivePath(string path) =>
        Path.IsPathRooted(path) ||
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment is "." or "..");

}
