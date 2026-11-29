using System.Globalization;
using System.Text;

namespace FamilyLibrarian.Application.Matching;

/// <summary>
/// Catalogues keep accents that release names and file metadata often drop, so comparisons ignore them on Latin
/// letters. In other scripts a combining mark makes a different letter, so those are kept. Letters without a
/// Unicode decomposition, such as "ø" or "ß", are unchanged.
/// </summary>
internal static class LatinAccents
{
    public static string Remove(string value)
    {
        if (Ascii.IsValid(value))
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        var onLatinLetter = false;
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                if (onLatinLetter) continue;
            }
            else
            {
                onLatinLetter = char.IsAsciiLetter(character);
            }

            builder.Append(character);
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>The comparison form of a text: compatibility characters unified, then Latin accents removed.</summary>
    public static string Fold(string value) => Remove(value.Normalize(NormalizationForm.FormKC));
}
