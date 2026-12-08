using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Matching;

namespace FamilyLibrarian.Application.Providers;

/// <summary>Server-side evidence for classification and future semantic resolution. Unknown is not conflict.</summary>
public sealed record CandidateSourceMetadata(
    string ProviderReference, ExternalProviderWorkEvidence Work, ExternalProviderEditionEvidence? Edition,
    ExternalProviderReleaseEvidence? Release, string? ExtensionsJson)
{
    public string Title => Work.Title;
}

public sealed record CandidateIdentityAssessment(
    BookIdentity RequestedMetadata, CandidateSourceMetadata SourceMetadata,
    ReleaseNameVerdict ReleaseEvidence, ReleaseTitleEvidence TitleEvidence,
    AuthorAffinityResult AuthorEvidence, IReadOnlyList<SeriesIdentityEvidence> SeriesEvidence,
    IdentityEvidenceState LanguageEvidence, IReadOnlyList<string> Contradictions,
    IReadOnlyList<ReleaseCondition> Conditions, WorkIdentityDecision Decision, IReadOnlyList<string> Reasons,
    IReadOnlyList<EvidenceFinding>? Findings = null)
{
    /// <summary>Stable, citable observations derived from the fields above. Never an input to <see cref="Decision"/>.</summary>
    public IReadOnlyList<EvidenceFinding> Findings { get; init; } = Findings ?? [];

    public WorkIdentityDecision WorkIdentity => Decision == WorkIdentityDecision.MatchWithConditions
        ? WorkIdentityDecision.Match : Decision;

    public bool HasStrongTitle => TitleEvidence.IsPositive &&
        (ReleaseTitleMatcher.Tokens(TitleEvidence.Expected).Sum(token => token.Length) > 3 || AuthorEvidence.HasStrongSupport) &&
        (TitleEvidence.State != IdentityEvidenceState.Fuzzy || AuthorEvidence.HasStrongSupport) &&
        (string.IsNullOrWhiteSpace(SourceMetadata.Title) ||
         ReleaseTitleMatcher.Tokens(SourceMetadata.Title).Length == TitleEvidence.Length ||
         HasExactStructuredAuthorSuffix());

    private bool HasExactStructuredAuthorSuffix()
    {
        var marker = SourceMetadata.Title.LastIndexOf(" by ", StringComparison.OrdinalIgnoreCase);
        return marker > 0 && TitleEvidence.Start == 0 &&
            ReleaseTitleMatcher.Tokens(SourceMetadata.Title[..marker]).Length == TitleEvidence.Length &&
            AuthorAffinity.EvaluateCredited(CreditedAuthors.Names(RequestedMetadata.Author, RequestedMetadata.Authors),
                SourceMetadata.Title[(marker + 4)..]).HasStrongSupport;
    }
}

/// <summary>Extraction and deterministic classification only; it cannot authorize acquisition.</summary>
public static class DeterministicCandidateIdentityResolver
{
    public static CandidateIdentityAssessment Assess(BookIdentity requested, ExternalProviderCandidate source)
    {
        var requestedTitles = new[] { requested.Title }.Concat(requested.AlternateTitles ?? []).ToArray();
        var titles = requestedTitles.Concat(requestedTitles.Select(value => WorkTitleCore.Reduce(value, requested.Author)))
            .Distinct(StringComparer.Ordinal).ToArray();
        var credited = CreditedAuthors.Names(requested.Author, requested.Authors);
        var release = ExternalReleaseNameEvidence.Evaluate(source.Release?.Name, titles, requested.Author, requested.Series, credited);
        var title = string.IsNullOrWhiteSpace(source.Title) ? release.TitleEvidence : titles
            .Select(expected => ReleaseTitleMatcher.Evaluate(expected, ReleaseTitleMatcher.Tokens(source.Title)))
            .OrderBy(evidence => evidence.State switch { IdentityEvidenceState.Exact => 0, IdentityEvidenceState.Compatible => 1, IdentityEvidenceState.Fuzzy => 2, _ => 3 }).FirstOrDefault();
        title ??= new(IdentityEvidenceState.Unknown, requested.Title, null, -1, 0, "No title or release name supplied.");
        if (!string.IsNullOrWhiteSpace(source.Title) && !title.IsPositive)
            title = title with { State = IdentityEvidenceState.Conflicting, Observed = source.Title, Reason = "Structured source title does not identify the requested work." };
        var structuredName = string.IsNullOrWhiteSpace(source.Title) ? ReleaseNameVerdict.None :
            ExternalReleaseNameEvidence.Evaluate(source.Title, titles, requested.Author, requested.Series, credited);
        var structuredAuthors = source.Work.Authors.Where(person => CreditedAuthors.IsAuthorRole(person.Role)).ToArray();
        var affinity = structuredAuthors.Length > 0
            ? structuredAuthors.Select(person => AuthorAffinity.EvaluateCredited(credited, person.Name)).OrderByDescending(value => value.Score).First()
            : release.AuthorAffinity ?? AuthorAffinity.EvaluateCredited(credited, null);
        if (affinity.Kind != AuthorAffinityKind.Conflict && structuredName.AuthorAffinity is { } titleAffinity && titleAffinity.Score > affinity.Score)
            affinity = titleAffinity;
        if (structuredName.AuthorAffinity?.Kind == AuthorAffinityKind.Conflict) affinity = structuredName.AuthorAffinity;
        if (affinity.Kind != AuthorAffinityKind.Conflict && release.AuthorAffinity is { } releaseAffinity && releaseAffinity.Score > affinity.Score)
            affinity = releaseAffinity;
        // Never discard a conflicting explicit release credit just because structured metadata agrees.
        if (release.AuthorAffinity?.Kind == AuthorAffinityKind.Conflict) affinity = release.AuthorAffinity;
        var seriesEvidence = (release.SeriesEvidence ?? []).ToList();
        foreach (var candidateSeries in source.Work.Series)
        {
            var expected = requested.Series?.FirstOrDefault(series =>
                ReleaseTitleMatcher.Tokens(DeterministicBookMatcher.RemoveArticleVariants(series.Name)).SequenceEqual(
                    ReleaseTitleMatcher.Tokens(DeterministicBookMatcher.RemoveArticleVariants(candidateSeries.Name))));
            var comparable = !string.IsNullOrWhiteSpace(expected?.Position) && !string.IsNullOrWhiteSpace(candidateSeries.Position);
            var state = !comparable ? IdentityEvidenceState.Unknown :
                ExternalReleaseNameEvidence.PositionsEqual(expected!.Position!, candidateSeries.Position!) ? IdentityEvidenceState.Exact : IdentityEvidenceState.Conflicting;
            seriesEvidence.Add(new(state, candidateSeries.Name, expected?.Position, candidateSeries.Position,
                comparable ? "Structured series positions compared within the same series." : "Series or position unknown; no contradiction."));
        }
        // Discard clearly unrelated names, but keep unresolved spellings, series labels and
        // collections for review. Failure to recognize those is not evidence of another work.
        if (string.IsNullOrWhiteSpace(source.Title) && title.State == IdentityEvidenceState.Unknown &&
            !string.IsNullOrWhiteSpace(source.Release?.Name) && ReleaseTitleMatcher.Tokens(requested.Title).Length > 0 &&
            !CandidateConfidence.HasIndependentAgreement(requested, source.Edition, seriesEvidence) &&
            !HasUnresolvedTitleEvidence(titles, release, requested, source, seriesEvidence))
            title = title with { State = IdentityEvidenceState.Conflicting, Observed = source.Release.Name, Reason = "The release name does not contain the requested title." };
        if (affinity.Kind == AuthorAffinityKind.Conflict && structuredAuthors.Length > 0 &&
            release.AuthorAffinity?.Kind != AuthorAffinityKind.Conflict &&
            structuredName.AuthorAffinity?.Kind != AuthorAffinityKind.Conflict &&
            title.State == IdentityEvidenceState.Exact &&
            CandidateConfidence.HasIndependentAgreement(requested, source.Edition, seriesEvidence) &&
            AuthorSpelling.IsVariant(requested.Author, affinity.DetectedAuthor))
            affinity = affinity with { Kind = AuthorAffinityKind.ContextCorroborated, Score = 55 };

        var language = source.Edition?.Language ?? release.AssertedLanguage;
        var languageState = string.IsNullOrWhiteSpace(language) ? IdentityEvidenceState.Unknown :
            LanguageAcceptance.IsAcceptedOrUnspecified(language, requested.Language) ? IdentityEvidenceState.Compatible : IdentityEvidenceState.Conflicting;
        var contradictions = new List<string>();
        if (title.State == IdentityEvidenceState.Conflicting) contradictions.Add(title.Reason);
        if (affinity.Kind == AuthorAffinityKind.Conflict) contradictions.Add($"Author conflicts: requested {requested.Author}, observed {affinity.DetectedAuthor}.");
        contradictions.AddRange(seriesEvidence.Where(value => value.State == IdentityEvidenceState.Conflicting)
            .Select(value => $"Series {value.Name} position conflicts: requested {value.ExpectedPosition}, observed {value.ObservedPosition}."));
        if (languageState == IdentityEvidenceState.Conflicting) contradictions.Add($"Language conflicts: requested {requested.Language ?? "default accepted language"}, observed {language}.");
        var conditions = (release.Conditions ?? []).Concat(structuredName.Conditions ?? []).Distinct().ToList();
        if (source.Release?.IsCollection == true) conditions.Add(new(ReleaseConditionKind.EditionReview, "Structured release is a collection.", EvidenceReasonCodes.CandidateCondition.Collection));
        if (source.Release?.IsSample == true) conditions.Add(new(ReleaseConditionKind.EditionReview, "Structured release is a sample.", EvidenceReasonCodes.CandidateCondition.Sample));
        if (source.Release?.IsAbridged == true && source.Release.IsUnabridged != true) conditions.Add(new(ReleaseConditionKind.EditionReview, "Structured release is abridged.", EvidenceReasonCodes.CandidateCondition.Abridged));
        var assessment = new CandidateIdentityAssessment(requested, new CandidateSourceMetadata(
            source.ProviderReference, source.Work, source.Edition, source.Release, source.ExtensionsJson), release, title, affinity, seriesEvidence,
            languageState, contradictions, conditions, WorkIdentityDecision.Ambiguous,
            [title.Reason, $"Author evidence: {affinity.Kind}.", "Unclassified descriptors are preserved without a penalty."]);
        var decision = contradictions.Count > 0 ? WorkIdentityDecision.Mismatch : !assessment.HasStrongTitle
            ? WorkIdentityDecision.Ambiguous : conditions.Count > 0 ? WorkIdentityDecision.MatchWithConditions : WorkIdentityDecision.Match;
        var decided = assessment with { Decision = decision };
        return decided with { Findings = CandidateEvidenceFindings.Build(decided) };
    }

    private static bool HasUnresolvedTitleEvidence(IReadOnlyList<string> titles, ReleaseNameVerdict release,
        BookIdentity requested, ExternalProviderCandidate source, List<SeriesIdentityEvidence> series)
    {
        var matchingSeries = series.Any(item => requested.Series?.Any(expected =>
            ReleaseTitleMatcher.Tokens(DeterministicBookMatcher.RemoveArticleVariants(expected.Name)).SequenceEqual(
                ReleaseTitleMatcher.Tokens(DeterministicBookMatcher.RemoveArticleVariants(item.Name)))) == true);
        if (matchingSeries || CollectionContainment.Evaluate(requested, source) == ContainmentVerdict.Contains) return true;
        var observed = release.IdentityTokens ?? [];
        var compact = string.Concat(observed);
        foreach (var title in titles.Concat(titles.Select(DeterministicBookMatcher.RemoveArticleVariants)))
        {
            var expected = ReleaseTitleMatcher.Tokens(title);
            // Word boundaries in names from other writing systems are not reliably comparable.
            if (expected.Any(token => token.Any(character => char.IsLetter(character) && !char.IsAscii(character))) &&
                observed.Any(token => token.Any(character => char.IsLetter(character) && !char.IsAscii(character)))) return true;
            if (release.TitleEvidence?.Length > 0) continue;
            var joined = string.Concat(expected);
            if (joined.Length >= 4 && compact.Contains(joined, StringComparison.Ordinal)) return true;
            // More than one local edit remains unresolved, never an automatic match.
            for (var start = 0; expected.Length > 1 && start + expected.Length <= observed.Count; start++)
            {
                var edits = 0;
                var anchored = release.AssertsExpectedAuthor;
                for (var offset = 0; offset < expected.Length && edits <= 2; offset++)
                {
                    var word = observed[start + offset];
                    if (expected[offset] == word) anchored |= word.Length >= 4;
                    else if (Math.Max(expected[offset].Length, word.Length) > 64) edits = 3;
                    else edits += AuthorAffinity.EditDistance(expected[offset], word);
                }
                if (anchored && edits <= 2) return true;
            }
        }
        return false;
    }
}
