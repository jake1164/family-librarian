using FamilyLibrarian.Application.Matching;

namespace FamilyLibrarian.Infrastructure.Tests.Matching;

[TestClass]
public sealed class PackagedTitleTests
{
    [TestMethod]
    [DataRow("Insurgent Movie Tie-in Edition (Divergent Series)", "Insurgent")]
    [DataRow("Insurgent (Movie Tie-In)", "Insurgent")]
    [DataRow("Insurgent: Movie Tie-in Edition", "Insurgent")]
    [DataRow("The Giver Movie Tie-In", "The Giver")]
    [DataRow("Divergent Collector's Edition", "Divergent")]
    [DataRow("The Hobbit (75th Anniversary Edition)", "The Hobbit")]
    public void PackagingIsRemoved(string title, string expected) =>
        Assert.AreEqual(expected, PackagedTitle.Clean(title));

    [TestMethod]
    [DataRow("Insurgent")]
    [DataRow("Insurgent (Divergent Series)")]
    [DataRow("Little Women: Complete Edition")]
    [DataRow("The Special Edition Murders")]
    [DataRow("Special Edition")]
    [DataRow("Dune: Messiah")]
    public void OtherTitlesAreUnchanged(string title) => Assert.AreEqual(title, PackagedTitle.Clean(title));
}
