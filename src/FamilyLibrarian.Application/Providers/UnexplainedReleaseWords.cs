using FamilyLibrarian.Application.Matching;

namespace FamilyLibrarian.Application.Providers;

/// <summary>
/// A release whose only description is its name, and whose name carries words the matcher cannot place beside the requested title
/// ("Audio Immersion Tunnel Season 1", "Svensk Utgåva"), is not picked automatically: it could be a subtitle, a serial, a
/// translation or a companion, and nothing deterministic can tell which. It goes to the requester's pick list instead. A source
/// that supplies its own title, and a copy matched by identifier, are judged on that evidence and are not affected.
/// </summary>
public static class UnexplainedReleaseWords
{
    private const int MaxWordsShown = 6;

    public static ExternalReleaseVerdict Apply(
        ExternalReleaseVerdict verdict, ExternalProviderCandidate candidate, ExternalProviderMatchVerdict match)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(match);
        if (verdict.IsRejected || verdict.RequiresConfirmation || !string.IsNullOrWhiteSpace(candidate.Title) ||
            match.Basis is null or BookMatchBasis.Identifier ||
            match.IdentityAssessment is not { Decision: WorkIdentityDecision.Match or WorkIdentityDecision.MatchWithConditions } assessment ||
            assessment.ReleaseEvidence.UnexplainedTokens.Count == 0)
        {
            return verdict;
        }

        var words = string.Join(' ', assessment.ReleaseEvidence.UnexplainedTokens.Take(MaxWordsShown));
        return ExternalReleaseVerdict.ReviewRequired(
            $"The release name has words beside the title that could not be accounted for ({words}); it may be another edition, " +
            "a translation or a companion, so it needs a person to choose it.");
    }
}
