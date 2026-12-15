using FamilyLibrarian.Application.Matching;

namespace FamilyLibrarian.Infrastructure.Tests.Matching;

[TestClass]
public sealed class MarketingTitleMatchingTests
{
    private const string Awful =
        "Denied Access: The New York Times bestselling Mitch Rapp series is back - don't miss this high-octane follow-up";

    [TestMethod]
    [DataRow("Vince Flynn & Don Bentley")]
    [DataRow("Vince Flynn, Don Bentley")]
    [DataRow("Don Bentley")]
    public void ACleanCatalogTitleMatchesAMarketingStuffedLibraryTitle(string libraryAuthor)
    {
        var result = new DeterministicBookMatcher().MatchByTitleAuthor(
            "Denied Access", "Don Bentley", [new CandidateBook("1", Awful, libraryAuthor)]);

        Assert.AreEqual(BookMatchDecision.Match, result.Decision);
    }
}
