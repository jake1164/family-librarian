using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Application.Security;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Evidence;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Security;

/// <summary>
/// The identity-relevant values an audio file's embedded tags carry, independent of the tag format (ID3, Vorbis comments).
/// Album is the book; Title is a track title and never judges the book.
/// </summary>
internal sealed record AudioTags(
    string Source,
    string? Title,
    string? Album,
    IReadOnlyList<string> AuthorCandidates,
    IReadOnlyList<string> Languages,
    string? Genre,
    string? Comment,
    IReadOnlyList<IdentityFact>? ProfileFacts = null,
    bool TitleNamesBook = false,
    bool LanguageUnreadable = false)
{
    /// <summary>
    /// What the file says the book is called. An album names the book. A title tag names it only where the container uses it that
    /// way (an MP4 audiobook's single title item); in an MP3 or Ogg stream it is a track title such as "Chapter 01" and never
    /// judges the book.
    /// </summary>
    public IReadOnlyList<string> BookTitles => new[] { Album, TitleNamesBook ? Title : null }
        .Where(title => !string.IsNullOrWhiteSpace(title)).Select(title => title!).Distinct(StringComparer.Ordinal).ToArray();
}

/// <summary>What was accepted for one request format: the language, and a production variant such as a dramatization.</summary>
internal sealed record AcceptedFormatTerms(string? Language, AcquisitionQuestionKind? Variant)
{
    public static async Task<AcceptedFormatTerms> FindAsync(
        IBookRequestFulfillmentStore? requestFulfillment, Guid requestFormatId, CancellationToken cancellationToken)
    {
        if (requestFulfillment is null) return new(null, null);
        var request = await requestFulfillment.FindByFormatIdAsync(requestFormatId, cancellationToken);
        var format = request?.Formats.SingleOrDefault(candidate => candidate.Id == requestFormatId);
        return new(format?.AcceptedLanguage, format?.AcceptedVariantKind);
    }
}

/// <summary>
/// The one comparison of audio tags with the Work being fulfilled, shared by every tag-based audio verifier so MP3 and
/// OGG/Opus follow the same rules (alpha.6 AUTOFIND 3a/3b).
/// </summary>
/// <remarks>
/// A file that cannot be judged (no usable tags, no author to compare, or descriptive text written in a language other than
/// the one accepted but not declared) returns exactly what an unverifiable format returns (<see cref="NoVerifierOutcome"/>),
/// so a built-in or manual source keeps its attested outcome and an external source stays held. Only a positive album and
/// author match clears; only an explicit contradiction (a different album, a different author, a declared or cue-word
/// language that conflicts) is an unmatched hold. A track title alone never contradicts or confirms the book.
/// </remarks>
internal static class AudioTagIdentity
{
    // ISO 639-2 values that explicitly say "no usable language": unknown, never a mismatch.
    private static readonly string[] UnspecifiedLanguages = ["und", "zxx", "mis", "mul"];

    public static AssetIdentityVerificationResult Evaluate(
        string verifierId, MediaAsset asset, WorkSummary expected, AudioTags? tags, string? acceptedLanguage,
        IBookMatcher bookMatcher) =>
        Evaluate(verifierId, asset, expected, tags, new AcceptedFormatTerms(acceptedLanguage, null), bookMatcher);

    public static AssetIdentityVerificationResult Evaluate(
        string verifierId, MediaAsset asset, WorkSummary expected, AudioTags? tags, AcceptedFormatTerms terms,
        IBookMatcher bookMatcher)
    {
        var acceptedLanguage = terms.Language;
        var authors = tags?.AuthorCandidates.ToArray() ?? [];
        var bookTitles = tags?.BookTitles ?? [];
        var trackTitle = bookTitles.Count == 0 ? tags?.Title : null;
        if (tags is null || (bookTitles.Count == 0 && trackTitle is null && authors.Length == 0))
        {
            return WithFacts(NoVerifierOutcome.For(asset),
                [new IdentityFact("ev-tags", EvidenceDimension.IdentityCorroboration,
                    EvidenceReasonCodes.ArtifactIdentityCorroboration.TagsAbsent, EvidencePolarity.Unknown), .. tags?.ProfileFacts ?? []]);
        }

        var facts = new List<IdentityFact>
        {
            new("ev-tag-source", EvidenceDimension.IdentityCorroboration,
                EvidenceReasonCodes.ArtifactIdentityCorroboration.TagSource, EvidencePolarity.Unknown, tags.Source)
        };

        facts.AddRange(tags.ProfileFacts ?? []);

        var expectedTitles = new[] { expected.Title }
            .Concat(expected.AlternateTitles ?? [])
            .Where(title => !string.IsNullOrWhiteSpace(title))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // Title: the same comparison for every audio format. Known packaging (a dramatization or part-of-set marker, an edition
        // marker, a series "Book N" that agrees with the catalog) is removed; what is left must be the requested title. A track
        // title alone cannot contradict or confirm it.
        var packaging = bookTitles.Select(title => AudioPackagingMarkers.Read(title, asset.BundleTrackCount)).ToArray();
        var editions = packaging.Select(packaged => AudioEditionMarker.Strip(packaged.CoreTitle)).ToArray();
        var agreement = WorkTitleAgreement.Evaluate(bookMatcher, expectedTitles, expected.PrimaryAuthor,
            expected.Series ?? [], editions.Select(edition => edition.CoreTitle).ToArray());
        facts.AddRange(editions.SelectMany(edition => edition.Facts(acceptedLanguage)).Distinct());
        if (bookTitles.Count > 0)
        {
            facts.Add(IdentityFacts.Title(agreement));
        }
        else
        {
            facts.Add(new IdentityFact("ev-title", EvidenceDimension.IdentityCorroboration,
                trackTitle is null
                    ? EvidenceReasonCodes.ArtifactIdentityCorroboration.TitleAbsent
                    : EvidenceReasonCodes.ArtifactIdentityCorroboration.TitleTrackOnly,
                EvidencePolarity.Unknown));
        }

        var titleAuthor = expected.PrimaryAuthor ?? "Unknown";
        var authorChecked = authors.Length > 0 && !string.IsNullOrWhiteSpace(expected.PrimaryAuthor);
        // A co-authored book may name any of its authors in the tags.
        var credited = CreditedAuthors.Names(expected.PrimaryAuthor, expected.Authors);
        var authorMatches = authorChecked && authors.Any(author => credited.Any(name => bookMatcher.AuthorMatches(name, author)));
        var spellingVariant = authorChecked && !authorMatches && agreement.Agrees &&
            ArtifactProfileComparer.HasCorroboration(facts, expected.Series ?? [], expected.Isbn13s) &&
            authors.Any(author => AuthorSpelling.IsVariant(expected.PrimaryAuthor, author));
        authorMatches |= spellingVariant;
        facts.Add(spellingVariant
            ? new IdentityFact("ev-author", EvidenceDimension.IdentityCorroboration,
                EvidenceReasonCodes.ArtifactIdentityCorroboration.AuthorSpellingVariant, EvidencePolarity.Weak)
            : IdentityFacts.Author(authorChecked, authorMatches));

        // Language. A declared tag always wins; otherwise a cue word; otherwise the language of the descriptive text.
        var declared = tags.Languages
            .Select(language => language.Trim())
            .Where(language => language.Length > 0 && !UnspecifiedLanguages.Contains(language, StringComparer.OrdinalIgnoreCase) &&
                LanguageAcceptance.IsRecognized(language))
            .ToArray();
        var markerLanguage = editions.Any(edition => edition.IsGerman);
        var languageConflict = markerLanguage && !LanguageAcceptance.IsAcceptedOrUnspecified("de", acceptedLanguage);
        string? inferredLanguage = null;
        var albumTitle = bookTitles.Count > 0 ? bookTitles[0] : null;
        if (declared.Length > 0)
        {
            var accepted = declared.Any(language => LanguageAcceptance.IsAcceptedOrUnspecified(language, acceptedLanguage));
            facts.Add(IdentityFacts.Language(declared, accepted));
            languageConflict |= !accepted;
        }
        else if (!markerLanguage && FindCue(tags, albumTitle, trackTitle, asset.OriginalFilename) is { } cue)
        {
            var accepted = LanguageAcceptance.IsAcceptedOrUnspecified(cue.Language, acceptedLanguage);
            if (!accepted)
            {
                facts.Add(new IdentityFact("ev-language", EvidenceDimension.Language,
                    EvidenceReasonCodes.ArtifactLanguage.CueConflicts, EvidencePolarity.Negative, $"cue:{cue.Phrase}"));
                languageConflict = true;
            }
        }
        else
        {
            var descriptive = string.Join(' ', new[] { tags.Comment, tags.Genre, string.Join(' ', bookTitles), trackTitle }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            if (LanguageFunctionWords.TryInfer(descriptive, out var inferred, out _))
            {
                var accepted = LanguageAcceptance.IsAcceptedOrUnspecified(inferred, acceptedLanguage);
                facts.Add(new IdentityFact("ev-language-inferred", EvidenceDimension.Language,
                    accepted
                        ? EvidenceReasonCodes.ArtifactLanguage.InferredMatchesRequest
                        : EvidenceReasonCodes.ArtifactLanguage.InferredConflicts,
                    accepted ? EvidencePolarity.Positive : EvidencePolarity.Negative,
                    $"inferred:{inferred}"));
                // The inference only decides on plentiful, one-sided evidence (see LanguageFunctionWords), so a
                // conflict is as firm as a declared tag. Held as "identity review" instead, the lab's German edition of
                // an English request sat in the queue looking like an open question after the retry loop had already
                // moved on.
                if (!accepted)
                {
                    inferredLanguage = inferred;
                    languageConflict = true;
                }
            }
        }

        if (!tags.LanguageUnreadable && !facts.Any(fact => fact.Dimension == EvidenceDimension.Language))
        {
            // Nothing declared or inferred: say so, so "not assessed" is a recorded observation rather than an absence.
            facts.Add(IdentityFacts.Language([], accepted: true));
        }

        // An explicit contradiction is an unmatched hold with its own cause.
        var titleContradicted = agreement.Kind == TitleAgreementKind.Different;
        var authorContradicted = authorChecked && !authorMatches;
        if (titleContradicted || authorContradicted || languageConflict)
        {
            return AssetIdentityVerificationResult.Unmatched(
                verifierId,
                Describe(expectedTitles, expected.PrimaryAuthor, string.Join("\" / \"", bookTitles), authors, declared, inferredLanguage,
                    acceptedLanguage, titleContradicted, authorContradicted, languageConflict),
                facts);
        }

        // More words than the requested title: a subtitle or a different product. Held for a person, never matched by guess.
        if (agreement.Kind == TitleAgreementKind.ExtraWords)
        {
            return AssetIdentityVerificationResult.Unmatched(
                verifierId,
                $"The file's title is \"{Bounded(agreement.Observed)}\", which is the requested title with more words after it " +
                $"(the catalog expects \"{string.Join("\" / \"", expectedTitles)}\"). That could be a subtitle or a different " +
                "product such as a serial, a translation or a companion, so a librarian should confirm it is the same book.",
                facts);
        }

        // The right book, but a different production. Held in reserve, so the search looks for the narrated audiobook; if none
        // is found the request reaches a person, who can release this one.
        // Audiobook tools often omit or repurpose the artist tag (it may hold the narrator), so a file with no author tag is judged on
        // its exact title alone. An author tag that is present but matches nothing was already held above.
        var authorAcceptable = authorMatches || !authorChecked;
        if (agreement.Agrees && authorAcceptable && packaging.Any(packaged => packaged.IsDramatized) &&
            terms.Variant != AcquisitionQuestionKind.DramatizedOnly)
        {
            return AssetIdentityVerificationResult.Unmatched(
                verifierId,
                "This is a dramatized adaptation of the requested book (a full-cast production with several actors, music " +
                "and sound effects), not the narrated audiobook. It is kept in reserve while a narrated copy is looked for; " +
                "if none is found, a librarian can release this one.",
                facts) with { HoldCode = EvidenceReasonCodes.IdentityHold.DramatizedAdaptation };
        }

        // An exact title, and an author that agrees or is absent, is what clears.
        if (agreement.Agrees && authorAcceptable)
        {
            return AssetIdentityVerificationResult.Match(verifierId, facts);
        }

        return WithFacts(NoVerifierOutcome.For(asset), facts);
    }

    private static AssetIdentityVerificationResult WithFacts(
        AssetIdentityVerificationResult result, IReadOnlyList<IdentityFact> facts) =>
        result with { Facts = facts };

    private static (string Language, string Phrase)? FindCue(
        AudioTags tags, string? album, string? trackTitle, string fileName)
    {
        foreach (var text in new[] { album, trackTitle, tags.Title, fileName })
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var tokens = new string(text.ToUpperInvariant().Select(static character => char.IsLetter(character) ? character : ' ').ToArray())
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (LanguageCueWords.TryFind(tokens, new bool[tokens.Length], out var language, out var start, out var length))
            {
                return (language, string.Join(' ', tokens.Skip(start).Take(length)));
            }
        }

        return null;
    }

    private static string Describe(
        IReadOnlyList<string> expectedTitles, string? expectedAuthor, string? albumTitle, IReadOnlyList<string> authors,
        string[] declaredLanguages, string? inferredLanguage, string? acceptedLanguage,
        bool titleContradicted, bool authorContradicted, bool languageConflict)
    {
        var parts = new List<string>();
        if (titleContradicted)
        {
            parts.Add($"the file's embedded title is \"{Bounded(albumTitle)}\" but the catalog expects one of \"{string.Join("\" / \"", expectedTitles)}\"");
        }

        if (authorContradicted)
        {
            parts.Add($"the file's artist tags name \"{Bounded(string.Join("\" / \"", authors))}\" but the catalog expects \"{expectedAuthor}\" (audiobook tags sometimes hold only the narrator)");
        }

        var reason = parts.Count == 0 ? string.Empty : $"Embedded audiobook tags didn't match the catalog entry: {string.Join("; ", parts)}.";
        if (languageConflict)
        {
            var language = declaredLanguages.Length > 0
                ? $"The audiobook's declared language ({Bounded(string.Join(", ", declaredLanguages))}) doesn't match"
                : inferredLanguage is not null
                    ? $"The audiobook's description and other text are written in another language ({inferredLanguage}), which doesn't match"
                    : "The audiobook's album, title or file name is worded in another language, which doesn't match";
            var languageReason = $"{language} the language accepted for this request" +
                $"{(string.IsNullOrWhiteSpace(acceptedLanguage) ? string.Empty : $" ({acceptedLanguage})")}.";
            reason = reason.Length == 0 ? languageReason : $"{reason} {languageReason}";
        }

        return reason;
    }

    private static string Bounded(string? value) =>
        ArtifactEvidence.Bound(value, 200) ?? string.Empty;
}
