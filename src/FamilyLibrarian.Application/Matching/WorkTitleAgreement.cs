using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Security;

namespace FamilyLibrarian.Application.Matching;

public enum TitleAgreementKind
{
    /// <summary>The file declares no title to compare.</summary>
    Absent = 0,

    /// <summary>The file's title is the requested work's title (after known packaging is removed).</summary>
    Equal,

    /// <summary>
    /// The file's title begins with the requested title and carries more words. A harmless subtitle ("A LitRPG Adventure") and a
    /// different product ("Audio Immersion Tunnel Season 1", "Svensk Utgåva") look the same to deterministic code, so this is neither
    /// a match nor a contradiction: it needs a person.
    /// </summary>
    ExtraWords,

    /// <summary>The file names something else.</summary>
    Different
}

public sealed record TitleAgreement(TitleAgreementKind Kind, string? Observed)
{
    public bool Agrees => Kind == TitleAgreementKind.Equal;
}

/// <summary>
/// The one comparison of a file's embedded title with the requested work, used by every identity verifier so the file suffix
/// never changes the outcome. The catalog title is the reference: the file's title must be it exactly once known packaging
/// (edition marker, part-of-set, a series "Book N" that agrees with the catalog) is removed. A title that merely starts with it
/// is <see cref="TitleAgreementKind.ExtraWords"/>, never a match ("Dune" must not accept "Dune Messiah", and "Dungeon Crawler
/// Carl" must not accept "Dungeon Crawler Carl: Audio Immersion Tunnel Season 1").
/// </summary>
public static class WorkTitleAgreement
{
    /// <param name="expectedTitles">The catalog title and its stored alternates.</param>
    /// <param name="expectedAuthor">Only lets the catalog title shed a trailing "by &lt;same author&gt;"; the author is judged separately.</param>
    /// <param name="catalogSeries">Used to remove a trailing "Book N" only when N agrees with the catalog's position.</param>
    /// <param name="observedTitles">The file's candidate book titles, with any format-specific packaging already removed.</param>
    public static TitleAgreement Evaluate(
        IBookMatcher matcher, IReadOnlyList<string> expectedTitles, string? expectedAuthor,
        IReadOnlyList<BookSeries> catalogSeries, IReadOnlyList<string> observedTitles)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        ArgumentNullException.ThrowIfNull(expectedTitles);
        ArgumentNullException.ThrowIfNull(catalogSeries);
        ArgumentNullException.ThrowIfNull(observedTitles);
        var observed = observedTitles.Where(title => !string.IsNullOrWhiteSpace(title))
            .Select(title => title.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (observed.Length == 0)
        {
            return new(TitleAgreementKind.Absent, null);
        }

        // StrictTitleAuthorMatches needs an author on both sides; the author is judged separately, so the same stand-in is used
        // for both and only the titles decide.
        var author = string.IsNullOrWhiteSpace(expectedAuthor) ? "Unknown" : expectedAuthor;
        TitleAgreement? extraWords = null;
        foreach (var title in observed)
        {
            var forms = new List<string> { title };
            if (AudioSeriesDesignation.StripConsistentWith(title, catalogSeries) is { } withoutSeries)
            {
                forms.Add(withoutSeries);
            }

            if (forms.Any(form => expectedTitles.Any(expected => matcher.StrictTitleAuthorMatches(expected, author, form, author))))
            {
                return new(TitleAgreementKind.Equal, title);
            }

            var begins = forms.Select(form => BeginsWithRequestedTitle(expectedTitles, expectedAuthor, form)).ToArray();
            if (begins.Contains(Continuation.AlternateTitle))
            {
                // The classic "Little Women; Or, Meg, Jo, Beth, and Amy" form names the same book a second way.
                return new(TitleAgreementKind.Equal, title);
            }

            if (extraWords is null && begins.Contains(Continuation.Words))
            {
                extraWords = new(TitleAgreementKind.ExtraWords, title);
            }
        }

        return extraWords ?? new(TitleAgreementKind.Different, string.Join(" / ", observed));
    }

    private enum Continuation { None, Words, AlternateTitle }

    private static Continuation BeginsWithRequestedTitle(IReadOnlyList<string> expectedTitles, string? expectedAuthor, string observed)
    {
        var tokens = ReleaseTitleMatcher.Tokens(observed);
        foreach (var expected in expectedTitles.Where(title => !string.IsNullOrWhiteSpace(title)))
        {
            var reduced = WorkTitleCore.Reduce(expected, expectedAuthor);
            foreach (var form in new[] { expected, reduced, DeterministicBookMatcher.RemoveArticleVariants(expected),
                         DeterministicBookMatcher.RemoveArticleVariants(reduced) }.Distinct(StringComparer.Ordinal))
            {
                var wanted = ReleaseTitleMatcher.Tokens(form);
                if (wanted.Length > 0 && tokens.Length > wanted.Length && tokens.Take(wanted.Length).SequenceEqual(wanted))
                {
                    return tokens[wanted.Length] == "OR" ? Continuation.AlternateTitle : Continuation.Words;
                }
            }
        }

        return Continuation.None;
    }
}
