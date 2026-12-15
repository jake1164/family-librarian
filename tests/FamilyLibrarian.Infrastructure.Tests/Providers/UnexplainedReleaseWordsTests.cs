using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

[TestClass]
public sealed class UnexplainedReleaseWordsTests
{
    private static readonly BookIdentity Requested = new("Dungeon Crawler Carl", "Matt Dinniman", [], Language: "en");

    [TestMethod]
    [DataRow("Matt Dinniman - Dungeon Crawler Carl Audio Immersion Tunnel Season 1 (2025) [M4B]")]
    public void ANameWithWordsBesideTheTitleIsNotPickedAutomatically(string releaseName)
    {
        var (candidate, match) = Assess(releaseName);

        var verdict = UnexplainedReleaseWords.Apply(ExternalReleaseVerdict.Acceptable, candidate, match);

        Assert.IsTrue(verdict.RequiresConfirmation, releaseName);
        Assert.IsFalse(verdict.IsRejected);
    }

    [TestMethod]
    public void ACleanNameIsLeftForAutomaticSelection()
    {
        var (candidate, match) = Assess("Matt Dinniman - Dungeon Crawler Carl (2020) [M4B]");

        var verdict = UnexplainedReleaseWords.Apply(ExternalReleaseVerdict.Acceptable, candidate, match);

        Assert.IsFalse(verdict.RequiresConfirmation, verdict.Reason);
    }

    [TestMethod]
    public void ASwedishCueWordNowReadsAsAnotherLanguage()
    {
        var assessment = Assess("Matt Dinniman - Dungeon Crawler Carl Svensk Utgaava (2025) [MP3]").Match.IdentityAssessment;

        Assert.IsNotNull(assessment);
        Assert.AreEqual("sv", assessment.ReleaseEvidence.AssertedLanguage);
        // The requester asked for English, so it is a language conflict: it goes to the requester's pick list, never auto.
        Assert.AreEqual(IdentityEvidenceState.Conflicting, assessment.LanguageEvidence);
    }

    [TestMethod]
    public void ASourceThatSuppliesItsOwnTitleIsNotSecondGuessedByTheReleaseName()
    {
        var candidate = new ExternalProviderCandidate("fixture",
            new ExternalProviderWorkEvidence("Dungeon Crawler Carl", null, [new BookAuthor("Matt Dinniman", "author")], [], []),
            Release: Release("Matt Dinniman - Dungeon Crawler Carl Season 1 extra words"));
        var assessment = DeterministicCandidateIdentityResolver.Assess(Requested, candidate);
        var match = new ExternalProviderMatchVerdict(BookMatchBasis.StrictTitleAuthor, false, IdentityAssessment: assessment);

        var verdict = UnexplainedReleaseWords.Apply(ExternalReleaseVerdict.Acceptable, candidate, match);

        Assert.IsFalse(verdict.RequiresConfirmation);
    }

    private static (ExternalProviderCandidate Candidate, ExternalProviderMatchVerdict Match) Assess(string releaseName)
    {
        var candidate = new ExternalProviderCandidate("fixture", ExternalProviderWorkEvidence.Empty, Release: Release(releaseName));
        var assessment = DeterministicCandidateIdentityResolver.Assess(Requested, candidate);
        return (candidate, new ExternalProviderMatchVerdict(BookMatchBasis.StrictTitleAuthor, false, IdentityAssessment: assessment));
    }

    private static ExternalProviderReleaseEvidence Release(string name) =>
        new(name, null, null, null, null, null, null, null, [], null);
}
