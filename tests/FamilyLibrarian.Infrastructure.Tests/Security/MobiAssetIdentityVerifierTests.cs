using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Requests;
using FamilyLibrarian.Infrastructure.Security;

namespace FamilyLibrarian.Infrastructure.Tests.Security;

[TestClass]
public sealed class MobiAssetIdentityVerifierTests
{
    [TestMethod]
    public void TheReaderFindsTitleAuthorAndLanguageInTheExthBlock()
    {
        var metadata = MobiMetadataReader.Parse(BuildMobi("Full Name", "Updated Title", "Jane Austen", "en"));

        Assert.IsNotNull(metadata);
        Assert.AreEqual("Updated Title | Full Name", string.Join(" | ", metadata.Titles));
        Assert.AreEqual("Jane Austen", string.Join(" | ", metadata.Creators));
        Assert.AreEqual("en", string.Join(" | ", metadata.Languages));
    }

    [TestMethod]
    public void HostileOrTruncatedInputReadsAsNothingInsteadOfThrowing()
    {
        var valid = BuildMobi("Full Name", "Updated Title", "Jane Austen", "en");
        Assert.IsNull(MobiMetadataReader.Parse([]));
        Assert.IsNull(MobiMetadataReader.Parse(new byte[4096]));
        for (var length = 0; length < valid.Length; length += 7)
        {
            _ = MobiMetadataReader.Parse(valid.AsSpan(0, length));
        }

        var hostile = (byte[])valid.Clone();
        for (var i = 78; i < hostile.Length; i += 3)
        {
            hostile[i] = 0xFF;
        }

        _ = MobiMetadataReader.Parse(hostile);
    }

    /// <summary>The same title and author must give the same verdict whether the book is an epub or a Kindle-format file.</summary>
    [TestMethod]
    [DataRow("Dune", "Frank Herbert", "Dune", "Frank Herbert", true)]
    [DataRow("Dune", "Frank Herbert", "Dune Messiah", "Frank Herbert", false)]
    [DataRow("Dune", "Frank Herbert", "Dune", "Someone Else", false)]
    [DataRow("Dungeon Crawler Carl", "Matt Dinniman", "Dungeon Crawler Carl: Audio Immersion Tunnel Season 1", "Matt Dinniman", false)]
    [DataRow("Little Women", "Louisa May Alcott", "Little Women; Or, Meg, Jo, Beth, and Amy", "Louisa May Alcott", true)]
    public async Task AnEbookIsJudgedTheSameWhateverItsSuffix(
        string title, string author, string fileTitle, string fileAuthor, bool matches)
    {
        var works = new StubWorks(title, author);
        var store = new NoRequests();
        var mobi = await new MobiAssetIdentityVerifier(works, new DeterministicBookMatcher(), store)
            .VerifyAsync(Asset(".azw3"), new MemoryStream(BuildMobi(fileTitle, null, fileAuthor, null)), CancellationToken.None);
        var epub = await new EpubAssetIdentityVerifier(works, new DeterministicBookMatcher(), store)
            .VerifyAsync(Asset(".epub"), BuildEpub(fileTitle, fileAuthor), CancellationToken.None);

        Assert.AreEqual(matches, mobi.IsMatch, "mobi");
        Assert.AreEqual(matches, epub.IsMatch, "epub");
    }

    [TestMethod]
    public async Task AFileThatIsNotAKindleBookIsHeldNotThrown()
    {
        var result = await new MobiAssetIdentityVerifier(new StubWorks("Dune", "Frank Herbert"), new DeterministicBookMatcher(), new NoRequests())
            .VerifyAsync(Asset(".mobi"), new MemoryStream(new byte[2048]), CancellationToken.None);

        Assert.IsFalse(result.IsMatch);
    }

    private static MediaAsset Asset(string format) => new(
        Guid.NewGuid(), editionId: null, RequestMediaType.Ebook, format, "book" + format, "stored" + format, sizeBytes: 1,
        new string('a', 64), "application/octet-stream", Guid.NewGuid(), sourceAcquisitionCandidateId: null, DateTimeOffset.UtcNow);

    private static byte[] BuildMobi(string fullName, string? updatedTitle, string author, string? language)
    {
        var exth = new List<byte>();
        var exthCount = 0;
        void Add(uint type, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            exth.AddRange(Be(type));
            exth.AddRange(Be((uint)(bytes.Length + 8)));
            exth.AddRange(bytes);
            exthCount++;
        }

        Add(100, author);
        if (updatedTitle is not null) Add(503, updatedTitle);
        if (language is not null) Add(524, language);
        var exthBlock = new List<byte>(Encoding.ASCII.GetBytes("EXTH"));
        exthBlock.AddRange(Be((uint)(exth.Count + 12)));
        exthBlock.AddRange(Be((uint)exthCount));
        exthBlock.AddRange(exth);

        const int headerLength = 232;
        var record0 = new byte[16 + headerLength];
        Encoding.ASCII.GetBytes("MOBI").CopyTo(record0, 16);
        Be(headerLength).CopyTo(record0, 20);
        Be(65001).CopyTo(record0, 28);
        Be(0x40).CopyTo(record0, 128);
        var nameBytes = Encoding.UTF8.GetBytes(fullName);
        var nameOffset = (uint)(record0.Length + exthBlock.Count);
        Be(nameOffset).CopyTo(record0, 84);
        Be((uint)nameBytes.Length).CopyTo(record0, 88);

        var file = new byte[78 + 16];
        Encoding.ASCII.GetBytes("BOOKMOBI").CopyTo(file, 60);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(76), 2);
        Be(94).CopyTo(file, 78);
        var rest = record0.Concat(exthBlock).Concat(nameBytes).ToArray();
        Be((uint)(94 + rest.Length)).CopyTo(file, 86);
        return file.Concat(rest).Concat(new byte[16]).ToArray();
    }

    private static byte[] Be(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static MemoryStream BuildEpub(string title, string creator)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "mimetype", "application/epub+zip");
            Write(archive, "META-INF/container.xml",
                """<container><rootfiles><rootfile full-path="OPS/content.opf" /></rootfiles></container>""");
            Write(archive, "OPS/content.opf",
                $"""<package><metadata><dc:title xmlns:dc="http://purl.org/dc/elements/1.1/">{System.Security.SecurityElement.Escape(title)}</dc:title><dc:creator xmlns:dc="http://purl.org/dc/elements/1.1/">{creator}</dc:creator></metadata><manifest /><spine /></package>""");
        }

        stream.Position = 0;
        return stream;
    }

    private static void Write(ZipArchive archive, string path, string contents)
    {
        using var writer = new StreamWriter(archive.CreateEntry(path).Open(), Encoding.UTF8);
        writer.Write(contents);
    }

    private sealed class StubWorks(string title, string author) : IWorkLookup
    {
        public Task<WorkSummary?> FindAsync(Guid workId, CancellationToken cancellationToken) =>
            Task.FromResult<WorkSummary?>(new WorkSummary(workId, title, author, []));
    }

    private sealed class NoRequests : IBookRequestFulfillmentStore
    {
        public Task<BookRequest?> FindByFormatIdAsync(Guid formatId, CancellationToken cancellationToken) =>
            Task.FromResult<BookRequest?>(null);
    }
}
