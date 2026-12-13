using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// Whether a copy a restricted source offered is, beyond reasonable doubt, the requested work and one that may be
/// used. Only such a copy may hold an ordinary download back: the hold costs the household a download it would have
/// had, so a result that merely shares words with the title never earns it. Uncertain results stay on the request
/// page for the administrator; they just hold nothing.
/// </summary>
internal static class RestrictedCopyMatch
{
    /// <summary>The source's own policy says the copy may not be acquired, so it is not a copy at all.</summary>
    public static bool IsBlocked(string? availability) =>
        string.Equals(availability, nameof(ProviderCandidateAvailability.Blocked), StringComparison.Ordinal);

    public static bool IsSure(FulfillmentOption option, string? requestedLanguage)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (CandidatePolicy.IsBlocked(option) ||
            CandidateConfidence.Classify(option) != CandidateConfidenceTier.Strong ||
            !LanguageAcceptance.IsAcceptedOrUnspecified(option.Language, requestedLanguage))
        {
            return false;
        }

        var assessment = option.IdentityAssessment;
        if (assessment is null)
        {
            return true;
        }

        // A condition (a collection, a sample, a qualifier needing review) means a person has something to check.
        if (assessment.Decision != WorkIdentityDecision.Match)
        {
            return false;
        }

        // A release name is the only evidence when the source gave no title of its own, and it carries words the
        // matcher cannot account for as readily as it finds the title inside them: "Hobbit Shadows" contains "Hobbit".
        // So the whole requested title must be there, in full, and nothing else in the name may be unexplained: not a
        // subtitle, not a companion, not a word the matcher cannot place. A shared identifier is the one exception,
        // because it names the edition outright.
        if (string.IsNullOrWhiteSpace(assessment.SourceMetadata.Title) && option.MatchBasis != BookMatchBasis.Identifier)
        {
            return assessment.TitleEvidence.State == IdentityEvidenceState.Exact &&
                assessment.ReleaseEvidence.UnexplainedTokens.Count == 0;
        }

        return true;
    }

    /// <summary>
    /// What a stored candidate recorded before the sure-match flag existed said about itself. Only the strongest bases
    /// count, and a recorded concern or a language other than the work's rules it out.
    /// </summary>
    public static bool WasSureWhenStored(SupervisedCandidate candidate, string? requestedLanguage) =>
        candidate.MatchBasis is nameof(BookMatchBasis.Identifier) or nameof(BookMatchBasis.StrictTitleAuthor) &&
        string.IsNullOrWhiteSpace(candidate.ReleaseConcern) &&
        LanguageAcceptance.IsAcceptedOrUnspecified(candidate.Language, requestedLanguage);
}
