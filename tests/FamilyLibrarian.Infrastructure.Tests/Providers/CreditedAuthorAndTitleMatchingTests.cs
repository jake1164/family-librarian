using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Acquisition;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Domain.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

[TestClass]
public sealed class CreditedAuthorAndTitleMatchingTests
{
    private static readonly BookIdentity CoAuthored = new("The Salt Road", "Ines Harrow", [],
        Authors: [new("Ines Harrow", "author"), new("Mara Quill", null), new("Orrin Vale", "narrator")]);

    [TestMethod]
    [DataRow("Mara Quill & Ines Harrow - The Salt Road (epub)")]
    [DataRow("Ines Harrow & Mara Quill - The Salt Road (epub)")]
    [DataRow("M. Quill & I. Harrow - The Salt Road (epub)")]
    [DataRow("Mara Quill - The Salt Road (epub)")]
    [DataRow("The Salt Road by Mara Quill and Ines Harrow")]
    public void AReleaseNamingTheBooksOwnAuthorsIsAPlainMatch(string releaseName)
    {
        var assessment = Assess(CoAuthored, releaseName);

        Assert.AreEqual(WorkIdentityDecision.Match, assessment.Decision, string.Join(' ', assessment.Contradictions));
        Assert.IsTrue(assessment.AuthorEvidence.HasStrongSupport);
    }

    [TestMethod]
    [DataRow("Mara Quill, Ines Harrow")]
    [DataRow("Mara Quill & Ines Harrow")]
    [DataRow("Mara Quill and Ines Harrow")]
    [DataRow("Mara Quill")]
    [DataRow("Quill, Mara & Harrow, Ines")]
    [DataRow("Mara Quill & Harrow, Ines")]
    [DataRow("Quill, Mara & Ines Harrow")]
    public void AStructuredCoAuthorCreditAgreesWithTheBook(string credit)
    {
        var assessment = Assess(CoAuthored, "release", "The Salt Road", credit);

        Assert.AreEqual(WorkIdentityDecision.Match, assessment.Decision, string.Join(' ', assessment.Contradictions));
    }

    [TestMethod]
    [DataRow("Bram Pole")]
    [DataRow("Mara Quill, Bram Pole")]
    // A narrator credited on the catalog work is not one of its authors.
    [DataRow("Orrin Vale")]
    [DataRow("Ines Quill & Mara Harrow")]
    [DataRow("Ines Quill, Mara Harrow")]
    [DataRow("Ines Mara Harrow Quill")]
    public void ACreditNamingSomeoneElseStillConflicts(string credit)
    {
        var assessment = Assess(CoAuthored, "release", "The Salt Road", credit);

        Assert.AreEqual(WorkIdentityDecision.Mismatch, assessment.Decision);
    }

    [TestMethod]
    [DataRow("Bram Pole & Mara Quill - The Salt Road (epub)")]
    [DataRow("Mara Quill - The Salt Road & The Ash Gate (epub)")]
    public void AnAmpersandThatDoesNotJoinTheBooksAuthorsStillNeedsReview(string releaseName)
    {
        var assessment = Assess(CoAuthored, releaseName);

        Assert.Contains(EvidenceReasonCodes.CandidateCondition.CombinedWork, assessment.Conditions.Select(condition => condition.Code));
    }

    [TestMethod]
    public void AnAmpersandInsideTheTitleIsNotACombinedWork()
    {
        var assessment = Assess(new("Salt & Smoke", "Mara Quill", []), "Mara Quill - Salt & Smoke (epub)");

        Assert.AreEqual(WorkIdentityDecision.Match, assessment.Decision);
    }

    [TestMethod]
    [DataRow("Example.Salt.Road.Atlas.Of.The.Coast")]
    [DataRow("Mara Quill - The Ash Gate (epub)")]
    [DataRow("Completely Different Book - Someone Else")]
    public void AReleaseNameThatIsNotTheRequestedTitleIsAMismatch(string releaseName)
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", []), releaseName);

        Assert.AreEqual(WorkIdentityDecision.Mismatch, assessment.Decision);
        Assert.AreEqual(IdentityEvidenceState.Conflicting, assessment.TitleEvidence.State);
    }

    [TestMethod]
    public void ATitleFragmentWithADatedCreditForAnotherAuthorIsNotTheRequestedWork()
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", []),
            "Example University Press - Salt Road The Harbor Party Since the Long War Vale, Orrin Sep 2010");

        Assert.AreEqual(WorkIdentityDecision.Mismatch, assessment.Decision);
        Assert.AreEqual(AuthorAffinityKind.Conflict, assessment.AuthorEvidence.Kind);
        Assert.IsTrue(assessment.Contradictions.Any(reason => reason.StartsWith("Author conflicts:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void LongUntrustedReleaseTextDoesNotMakeDatedCreditExtractionTimeOut()
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", []), new string('x', 50_000));

        Assert.AreEqual(WorkIdentityDecision.Mismatch, assessment.Decision);
    }

    [TestMethod]
    [DataRow("Salt Road")]
    [DataRow("Salt.Road.2026.RETAIL.EPUB")]
    [DataRow("Salt Road (v5.0) (epub)")]
    [DataRow("Mara Quill - Salt Road A Novel")]
    [DataRow("Salt Road Illustrated Mara Quill")]
    public void ATitleWithoutItsArticleStillMatchesWhenItStandsAloneOrTheAuthorAgrees(string releaseName)
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", []), releaseName);

        Assert.AreEqual(WorkIdentityDecision.Match, assessment.Decision, string.Join(' ', assessment.Contradictions));
    }

    [TestMethod]
    public void AResultThatSaysNothingAboutItselfStaysUnsettled()
    {
        var assessment = DeterministicCandidateIdentityResolver.Assess(
            CoAuthored, new ExternalProviderCandidate("empty", ExternalProviderWorkEvidence.Empty));

        Assert.AreEqual(WorkIdentityDecision.Ambiguous, assessment.Decision);
    }

    [TestMethod]
    [DataRow("Salt Road A Novel (epub)", WorkIdentityDecision.Match)]
    [DataRow("Salt Road: A Journey Home (epub)", WorkIdentityDecision.Match)]
    [DataRow("Salt Road Unabridged MP3", WorkIdentityDecision.Match)]
    [DataRow("Salt Road Abridged MP3", WorkIdentityDecision.MatchWithConditions)]
    public void ArticleOmissionWithEditionPackagingDoesNotIdentifyAnotherBook(string releaseName, WorkIdentityDecision decision)
    {
        Assert.AreEqual(decision, Assess(new("The Salt Road", "Mara Quill", []), releaseName).Decision);
    }

    [TestMethod]
    [DataRow("Mara Quill - TheSaltRoad (epub)")]
    [DataRow("Mara Quill - SaltRoad (epub)")]
    [DataRow("Mara Quill - The Saltt Roadd (epub)")]
    public void UnresolvedWordBoundariesOrSpellingStayReviewable(string releaseName)
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", []), releaseName);

        Assert.AreEqual(WorkIdentityDecision.Ambiguous, assessment.Decision);
        Assert.AreEqual(IdentityEvidenceState.Unknown, assessment.TitleEvidence.State);
    }

    [TestMethod]
    public void AnUnmarkedSubtitleWithoutAuthorEvidenceStaysUnresolved()
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", []), "Salt Road A Journey Home (epub)");

        Assert.AreEqual(WorkIdentityDecision.Ambiguous, assessment.Decision);
        Assert.AreEqual(IdentityEvidenceState.Partial, assessment.TitleEvidence.State);
    }

    [TestMethod]
    public void SpacingInAnotherWritingSystemIsNotAContradiction()
    {
        var assessment = Assess(new("星の旅人", "森花子", []), "森花子 - 星 の 旅人 (epub)");

        Assert.AreEqual(WorkIdentityDecision.Ambiguous, assessment.Decision);
    }

    [TestMethod]
    public void ASeriesOnlyNameWithoutAComparableNumericPositionStaysReviewable()
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", [], Series: [new("Harbor Tales", "2")]),
            "Mara Quill - Harbor Tales II (epub)");

        Assert.AreEqual(WorkIdentityDecision.Ambiguous, assessment.Decision);
    }

    [TestMethod]
    public void AnAlternateScriptTitleDoesNotMakeUnrelatedLatinReleasesReviewable()
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", [], AlternateTitles: ["星の旅人"]),
            "Completely Different Book - Someone Else");

        Assert.AreEqual(WorkIdentityDecision.Mismatch, assessment.Decision);
    }

    [TestMethod]
    public void AnUnrelatedStructuredSeriesDoesNotMakeAnotherTitleReviewable()
    {
        var requested = new BookIdentity("The Salt Road", "Mara Quill", [], Series: [new("Harbor Tales", "2")]);
        var source = new ExternalProviderCandidate("fixture",
            new ExternalProviderWorkEvidence("", null, [], [new("Other Series", null)], []),
            Release: Release("Completely Different Book - Someone Else"));

        Assert.AreEqual(WorkIdentityDecision.Mismatch, DeterministicCandidateIdentityResolver.Assess(requested, source).Decision);
    }

    [TestMethod]
    public void ACollectionThatExplicitlyContainsTheRequestedSeriesPositionStaysReviewable()
    {
        var assessment = Assess(new("The Salt Road", "Mara Quill", [], Series: [new("Harbor Tales", "2")]),
            "Mara Quill - Harbor Tales Books 1-3 (collection epub)");

        Assert.AreEqual(WorkIdentityDecision.Ambiguous, assessment.Decision);
        Assert.IsTrue(assessment.Conditions.Count > 0);
    }

    [TestMethod]
    [DataRow("Salt Road Abridged MP3", AcquisitionQuestionKind.AbridgedOnly)]
    [DataRow("Salt Road Part 1 of 2 MP3", AcquisitionQuestionKind.PartsOnly)]
    public void EditionAndPartChoicesRemainAvailableWithoutAnAuthorCredit(string name, AcquisitionQuestionKind expected)
    {
        var requested = new BookIdentity("The Salt Road", "Mara Quill", []);
        var assessment = Assess(requested, name);
        var verdict = ExternalReleasePolicy.Evaluate(assessment.SourceMetadata.Release, RequestMediaType.Audiobook,
            assessment.ReleaseEvidence.Part, assessment);
        var option = new FulfillmentOption("example-source", "fixture", Guid.Empty, null, RequestMediaType.Audiobook,
            OptionKind.DirectAcquisition, AcquisitionMethod.DirectDownload, "mp3", null, null, null, null, null, null, null, null, null,
            RequiresReleaseConfirmation: verdict.RequiresConfirmation, ReleaseConcern: verdict.Reason,
            FragmentOnlyConcern: assessment.ReleaseEvidence.Part is not null, IdentityAssessment: assessment);

        Assert.AreEqual(expected, AcquisitionQuestionPolicy.KindOf(requested, option, ProviderConfidenceLevel.Liberal));
    }

    [TestMethod]
    public void AnAgreeingIdentifierKeepsAnUntitledReleaseForReview()
    {
        var source = new ExternalProviderCandidate("isbn", ExternalProviderWorkEvidence.Empty,
            Edition: new ExternalProviderEditionEvidence(null, null, null, [new("isbn13", "9780000000002")]),
            Release: Release("9780000000002 retail"));

        var assessment = DeterministicCandidateIdentityResolver.Assess(
            new("The Salt Road", "Mara Quill", ["9780000000002"]), source);

        Assert.AreEqual(WorkIdentityDecision.Ambiguous, assessment.Decision);
    }

    private static CandidateIdentityAssessment Assess(
        BookIdentity requested, string releaseName, string title = "", string? author = null) =>
        DeterministicCandidateIdentityResolver.Assess(requested, new ExternalProviderCandidate(
            "fixture",
            new ExternalProviderWorkEvidence(title, null, author is null ? [] : [new BookAuthor(author, "author")], [], []),
            Release: Release(releaseName)));

    private static ExternalProviderReleaseEvidence Release(string name) =>
        new(name, null, null, null, null, null, null, null, [], null);
}
