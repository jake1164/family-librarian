using System.Text;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;

namespace FamilyLibrarian.Infrastructure.Tests.Matching;

/// <summary>
/// Catalogues keep accents; release names and file metadata often drop them.
/// The two spellings are one word, not a typo and not a different book.
/// </summary>
[TestClass]
public sealed class AccentTitleMatchingTests
{
    private readonly DeterministicBookMatcher matcher = new();

    [TestMethod]
    [DataRow("The Harbour Café", "Jane Writer - The Harbour Cafe (retail) (epub)")]
    [DataRow("The Harbour Cafe", "Jane Writer - The Harbour Café (epub)")]
    [DataRow("Les Misérables", "Victor Hugo - Les Miserables")]
    [DataRow("The Crème Brûlée Café", "The Creme Brulee Cafe")]
    [DataRow("Émile", "Emile")]
    public void AnAccentDifferenceInAReleaseNameIsExactTitleEvidence(string requested, string release)
    {
        var evidence = ReleaseTitleMatcher.Evaluate(requested, ReleaseTitleMatcher.Tokens(release));

        Assert.AreEqual(IdentityEvidenceState.Exact, evidence.State, evidence.Reason);
    }

    [TestMethod]
    public void ADecomposedAccentDoesNotSplitAWord()
    {
        var decomposed = "The Harbour Café".Normalize(NormalizationForm.FormD);

        CollectionAssert.AreEqual(
            ReleaseTitleMatcher.Tokens("The Harbour Cafe"), ReleaseTitleMatcher.Tokens(decomposed));
    }

    [TestMethod]
    public void LibraryMetadataWithoutTheAccentIsTheRequestedBook()
    {
        Assert.IsTrue(matcher.TitleMatches("The Harbour Café", "The Harbour Cafe"));
        Assert.IsTrue(matcher.StrictTitleAuthorMatches(
            "The Harbour Café", "Renée Brontë", "The Harbour Cafe", "Bronte, Renee"));
        Assert.IsTrue(matcher.AuthorMatches("Renée Brontë", "Renee Bronte"));
    }

    // These checks search the release name with patterns built from its words, so
    // both have to ignore accents or the check silently stops finding anything.
    [TestMethod]
    [DataRow("Another Story: Café Nights, 6")]
    [DataRow("Another Story: Cafe Nights, 6")]
    public void AnAccentedSeriesLabelForAnotherBookIsStillRejected(string release)
    {
        var verdict = ExternalReleaseNameEvidence.Evaluate(release, ["Café Nights"], "Jane Writer");

        Assert.AreEqual(IdentityEvidenceState.Conflicting, verdict.TitleEvidence!.State);
    }

    [TestMethod]
    [DataRow("Jane Writer - The Lantern (Rêve Harbour 2)")]
    [DataRow("Jane Writer - The Lantern (Reve Harbour 2)")]
    public void ADifferentPositionInAnAccentedSeriesStillConflicts(string release)
    {
        var verdict = ExternalReleaseNameEvidence.Evaluate(
            release, ["The Lantern"], "Jane Writer", [new BookSeries("Rêve Harbour", "1")]);

        var series = verdict.SeriesEvidence!.Single(value => value.ExpectedPosition == "1");
        Assert.AreEqual(IdentityEvidenceState.Conflicting, series.State);
        Assert.AreEqual("2", series.ObservedPosition);
    }

    [TestMethod]
    public void AccentedReleaseNamesKeepAuthorSupportAndTheNarratorsSpelling()
    {
        var verdict = ExternalReleaseNameEvidence.Evaluate(
            "Renée Brontë - The Harbour Café read by Zoë Brooks", ["The Harbour Cafe"], "Renee Bronte");

        Assert.IsTrue(verdict.AssertsExpectedTitle);
        Assert.IsTrue(verdict.AssertsExpectedAuthor);
        Assert.AreEqual("Zoë Brooks", verdict.AssertedNarrator);
    }

    [TestMethod]
    [DataRow("Die Abschussliste (ungekürzt)", "de")]
    [DataRow("Die Abschussliste (ungekurzt)", "de")]
    [DataRow("Le Phare intégrale", "fr")]
    [DataRow("Le Phare integrale", "fr")]
    public void LanguageCueWordsAreFoundWithOrWithoutAccents(string release, string language)
    {
        var verdict = ExternalReleaseNameEvidence.Evaluate(release, ["Die Abschussliste", "Le Phare"], null);

        Assert.AreEqual(language, verdict.AssertedLanguage);
    }

    [TestMethod]
    public void IgnoringAccentsDoesNotMatchADifferentWordOrAuthor()
    {
        Assert.IsFalse(matcher.TitleMatches("The Harbour Café", "The Harbour Cave"));
        Assert.IsFalse(matcher.AuthorMatches("Renée Brontë", "Renee Brontez"));
    }

    // Outside the Latin alphabet a combining mark makes a different letter:
    // Japanese voiced kana, Cyrillic short i and io.
    [TestMethod]
    [DataRow("が", "か")]
    [DataRow("パ", "ハ")]
    [DataRow("й", "и")]
    [DataRow("ё", "е")]
    public void MarksInOtherScriptsStayPartOfTheWord(string marked, string unmarked)
    {
        CollectionAssert.AreNotEqual(ReleaseTitleMatcher.Tokens(marked), ReleaseTitleMatcher.Tokens(unmarked));
        Assert.IsFalse(matcher.TitleMatches(marked, unmarked));
    }

    [TestMethod]
    public void HangulIsUnchanged()
    {
        const string title = "한글 책";

        Assert.AreEqual(title, string.Join(' ', ReleaseTitleMatcher.Tokens(title)));
    }
}
