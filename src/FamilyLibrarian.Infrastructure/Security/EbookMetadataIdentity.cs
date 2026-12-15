using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Security;

/// <summary>What an ebook file declares about itself, independent of the container it was read from.</summary>
internal sealed record EbookMetadata(
    IReadOnlyList<string> Titles, IReadOnlyList<string> Creators, IReadOnlyList<string> Languages);

/// <summary>
/// The one comparison of an ebook's embedded title, author and language with the Work being fulfilled, shared by every ebook
/// verifier (EPUB, MOBI/AZW) so the file suffix never changes the outcome. Container-specific facts are supplied by the caller.
/// </summary>
internal static class EbookMetadataIdentity
{
    /// <param name="completenessFacts">Container observations recorded before the identity facts (they never feed the verdict).</param>
    /// <param name="profileFacts">Container observations recorded after the author fact; a spelling-only author exception needs them as corroboration.</param>
    public static AssetIdentityVerificationResult Evaluate(
        string verifierId, WorkSummary expected, EbookMetadata metadata, AcceptedFormatTerms terms,
        IReadOnlyList<IdentityFact> completenessFacts, IReadOnlyList<IdentityFact> profileFacts, IBookMatcher bookMatcher)
    {
        var expectedTitles = new[] { expected.Title }
            .Concat(expected.AlternateTitles ?? [])
            .Where(title => !string.IsNullOrWhiteSpace(title))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var agreement = WorkTitleAgreement.Evaluate(bookMatcher, expectedTitles, expected.PrimaryAuthor,
            expected.Series ?? [], metadata.Titles);
        var titleMatches = agreement.Agrees;
        // A co-authored book may name any of its authors in the file.
        var credited = CreditedAuthors.Names(expected.PrimaryAuthor, expected.Authors);
        var authorMatches = metadata.Creators.Any(creator => credited.Any(author => bookMatcher.AuthorMatches(author, creator)));
        // Observations only (recorded as evidence); they never feed the verdict below.
        var facts = new List<IdentityFact>(completenessFacts)
        {
            IdentityFacts.Title(agreement),
            IdentityFacts.Author(metadata.Creators.Count > 0, authorMatches)
        };
        facts.AddRange(profileFacts);
        // Observe language even when identity differs: an author exception must never conceal a language conflict.
        var acceptedLanguage = terms.Language;
        var languageAccepted = metadata.Languages.Count == 0 ||
            metadata.Languages.Any(language => LanguageAcceptance.IsAcceptedOrUnspecified(language, acceptedLanguage));
        facts.Add(IdentityFacts.Language(metadata.Languages, languageAccepted));
        if (terms.Variant == AcquisitionQuestionKind.CollectionContaining && !titleMatches)
        {
            facts.Add(new("ev-accepted-collection", EvidenceDimension.IdentityAttestation,
                EvidenceReasonCodes.ArtifactIdentityAttestation.CollectionConsentRecorded, EvidencePolarity.Condition));
            var contains = facts.Any(f => f.Code is EvidenceReasonCodes.ArtifactProfile.TocEntry or EvidenceReasonCodes.ArtifactProfile.Heading &&
                f.Value is not null && bookMatcher.TitleMatches(expected.Title, f.Value));
            if (!contains)
            {
                return AssetIdentityVerificationResult.Unmatched(verifierId,
                    "The accepted collection does not identify the requested work in its contents or headings.", facts)
                    with { HoldCode = EvidenceReasonCodes.IdentityHold.CollectionMissingRequestedWork };
            }

            titleMatches = true;
            facts[facts.FindIndex(f => f.FindingId == "ev-title")] = new("ev-title", EvidenceDimension.IdentityCorroboration,
                EvidenceReasonCodes.ArtifactIdentityCorroboration.ContainsRequestedWork, EvidencePolarity.Positive);
        }

        if (!authorMatches && agreement.Agrees &&
            ArtifactProfileComparer.HasCorroboration(facts, expected.Series ?? [], expected.Isbn13s) &&
            metadata.Creators.Any(creator => AuthorSpelling.IsVariant(expected.PrimaryAuthor, creator)))
        {
            authorMatches = true;
            facts[facts.FindIndex(f => f.FindingId == "ev-author")] = new IdentityFact("ev-author",
                EvidenceDimension.IdentityCorroboration, EvidenceReasonCodes.ArtifactIdentityCorroboration.AuthorSpellingVariant,
                EvidencePolarity.Weak);
        }

        if (!titleMatches || !authorMatches)
        {
            return AssetIdentityVerificationResult.Unmatched(verifierId, DescribeTitleAuthorMismatch(
                expectedTitles, expected.PrimaryAuthor ?? string.Empty, agreement, metadata.Creators, titleMatches, authorMatches), facts);
        }

        // Consent is specific to the selected language, including English. Missing metadata remains eligible; an explicit
        // mismatch does not.
        if (!languageAccepted)
        {
            return AssetIdentityVerificationResult.Unmatched(
                verifierId,
                $"The file's embedded language ({string.Join(", ", metadata.Languages)}) doesn't match the language " +
                $"accepted for this request{(string.IsNullOrWhiteSpace(acceptedLanguage) ? string.Empty : $" ({acceptedLanguage})")}.",
                facts);
        }

        return AssetIdentityVerificationResult.Match(verifierId, facts);
    }

    /// <summary>
    /// The one piece of information a librarian actually needs to decide whether this is the right book: the catalog's
    /// expectation next to what the file itself declares, for whichever of title/author didn't line up.
    /// </summary>
    private static string DescribeTitleAuthorMismatch(
        IReadOnlyList<string> expectedTitles,
        string expectedAuthor,
        TitleAgreement title,
        IReadOnlyList<string> foundCreators,
        bool titleMatches,
        bool authorMatches)
    {
        var expected = string.Join("\" / \"", expectedTitles);
        var parts = new List<string>();
        if (!titleMatches)
        {
            parts.Add(title.Kind switch
            {
                TitleAgreementKind.Absent => $"the file has no embedded title (catalog expects \"{expected}\")",
                TitleAgreementKind.ExtraWords =>
                    $"the file's embedded title is \"{Bounded(title.Observed)}\", which is the requested title with more words after it " +
                    $"(catalog expects \"{expected}\"); that could be a subtitle or a different product such as a serial, a translation or a " +
                    "companion, so a librarian should confirm it is the same book",
                _ => $"the file's embedded title is \"{Bounded(title.Observed)}\" but the catalog expects one of \"{expected}\""
            });
        }

        if (!authorMatches)
        {
            parts.Add(foundCreators.Count == 0
                ? $"the file has no embedded author (catalog expects \"{expectedAuthor}\")"
                : $"the file's embedded author is \"{Bounded(string.Join("\" / \"", foundCreators))}\" but the catalog expects \"{expectedAuthor}\"");
        }

        return $"Embedded metadata didn't match the catalog entry: {string.Join("; ", parts)}.";
    }

    private static string Bounded(string? value) => ArtifactEvidence.Bound(value, 200) ?? string.Empty;
}
