using FamilyLibrarian.Application.Publishing;

namespace FamilyLibrarian.Infrastructure.Tests.Publishing;

[TestClass]
public sealed class AudiobookshelfUploadPathTests
{
    [TestMethod]
    public void AnOrdinaryTitleAndAuthorArePredictedExactlyAsTheyAreWritten()
    {
        var paths = AudiobookshelfUploadPath.TryPredict("The Hobbit", "J. R. R. Tolkien", out var exact);

        Assert.IsTrue(exact);
        Assert.AreEqual("J. R. R. Tolkien|The Hobbit", string.Join("|", paths!.Single()));
    }

    [TestMethod]
    public void WithoutAnAuthorTheFolderIsJustTheTitle()
    {
        var paths = AudiobookshelfUploadPath.TryPredict("The Hobbit", "  ", out _);

        Assert.AreEqual("The Hobbit", string.Join("|", paths!.Single()));
    }

    [TestMethod]
    public void PunctuationAndSpacingAreNeverFoldedAway()
    {
        var plain = AudiobookshelfUploadPath.TryPredict("AB", "X", out _)!.Single();
        var dashed = AudiobookshelfUploadPath.TryPredict("A-B", "X", out _)!.Single();
        var spaced = AudiobookshelfUploadPath.TryPredict("A B", "X", out _)!.Single();

        Assert.AreNotEqual(plain[1], dashed[1]);
        Assert.AreNotEqual(plain[1], spaced[1]);
        Assert.AreNotEqual(dashed[1], spaced[1]);
    }

    [TestMethod]
    public void ADocumentedColonReplacementIsPredictedWithBothSpacingsAndIsNotExact()
    {
        var paths = AudiobookshelfUploadPath.TryPredict("Dune: Messiah", "Frank Herbert", out var exact);

        Assert.IsFalse(exact, "An absent folder proves nothing when the name depends on a loosely documented rewrite.");
        var folders = paths!.Select(path => path[1]).ToArray();
        Assert.AreEqual("Dune -  Messiah|Dune - Messiah", string.Join("|", folders.Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    [DataRow("Who Moved My Cheese?", "Spencer Johnson")]
    [DataRow("A <Title>", "X")]
    [DataRow("Star*Wars", "X")]
    [DataRow("a|b", "X")]
    [DataRow("Say \"Hello\"", "X")]
    [DataRow("Cinder Gate", "AC/DC")]
    [DataRow("Back\\Slash", "X")]
    [DataRow("Trailing dot.", "X")]
    [DataRow(".Hidden", "X")]
    [DataRow(" Leading space", "X")]
    [DataRow("Trailing space ", "X")]
    [DataRow("CON", "X")]
    [DataRow("nul.txt", "X")]
    [DataRow("Tab\tInside", "X")]
    public void ANameAudiobookshelfMayRewriteIsNotPredictedAtAll(string title, string author)
    {
        Assert.IsNull(AudiobookshelfUploadPath.TryPredict(title, author, out _));
    }

    [TestMethod]
    public void AnEmptyTitleOrAVeryLongOneIsNotPredicted()
    {
        Assert.IsNull(AudiobookshelfUploadPath.TryPredict("", "X", out _));
        Assert.IsNull(AudiobookshelfUploadPath.TryPredict(new string('a', 101), "X", out _));
        Assert.IsNotNull(AudiobookshelfUploadPath.TryPredict(new string('a', 100), "X", out _));
    }

    [TestMethod]
    [DataRow("HTTPS://Abs.Example:443/", "https://abs.example")]
    [DataRow("http://abs.example:80", "http://abs.example")]
    [DataRow("https://abs.example/audio/", "https://abs.example/audio")]
    [DataRow("https://abs.example:8443/audio//", "https://abs.example:8443/audio")]
    [DataRow("https://user:secret@abs.example/path?token=abc#frag", "https://abs.example/path")]
    public void TheDestinationIsComparedWithoutCredentialsQueryOrTrailingSlash(string address, string expected)
    {
        Assert.AreEqual(expected, AudiobookshelfUploadPath.NormalizeDestination(address));
    }
}
