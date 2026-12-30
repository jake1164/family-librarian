using System.Text.RegularExpressions;

namespace FamilyLibrarian.Application.Matching;

/// <summary>The title to show for a book whose catalog record names one printing's packaging.</summary>
/// <remarks>
/// Narrower than <see cref="WorkTitleCore"/>, which only widens comparisons: this changes what people see and what is
/// saved, so only a title that carries tie-in or special-edition wording is touched.
/// </remarks>
public static class PackagedTitle
{
    private const string Wording =
        @"(?:(?:the\s+)?(?:official\s+)?(?:movie|film|tv|television)[\s-]+tie[\s-]?in(?:\s+edition)?" +
        @"|(?:(?:\d+(?:st|nd|rd|th)\s+)?anniversary|special|collector['’]?s|deluxe|limited|exclusive)\s+edition)";

    private static readonly Regex BracketedWording = new(
        $@"\s*[\(\[]\s*{Wording}\s*[\)\]]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingWording = new(
        $@"(?:\s*[:,\-–—]\s*|\s+){Wording}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // "(Divergent Series)" goes only along with the wording above: on its own it helps tell books apart.
    private static readonly Regex SeriesQualifier = new(
        @"\s*[\(\[][^\(\)\[\]]*\bseries\b[^\(\)\[\]]*[\)\]]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary><paramref name="title"/> without its packaging, or unchanged when it has none.</summary>
    public static string Clean(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var current = title.Trim();
        var packaged = false;
        while (true)
        {
            var next = BracketedWording.Replace(current, string.Empty);
            next = TrailingWording.Replace(next, string.Empty);
            if (next.Length < current.Length && next.Length > 0)
            {
                packaged = true;
            }
            else
            {
                next = SeriesQualifier.Replace(current, string.Empty);
            }

            if (next.Length == current.Length || next.Length == 0)
            {
                return packaged ? current : title.Trim();
            }

            current = next;
        }
    }
}
