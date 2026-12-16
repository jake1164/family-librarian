using System.Net;
using System.Text;

namespace FamilyLibrarian.Application.Providers;

/// <summary>What may be repeated of the words a source sends.</summary>
public static class ProviderText
{
    private const int MaxAlertLength = 300;

    /// <summary>
    /// Text with path or URL syntax, plain or encoded, gives way to the replacement: it is informational, and clients
    /// may turn it into a link.
    /// </summary>
    public static string? WithoutLinks(string? value, string? replacement = null)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var decoded = value;
        for (var i = 0; i < 3; i++)
        {
            var next = Uri.UnescapeDataString(WebUtility.HtmlDecode(decoded));
            if (next == decoded) break;
            decoded = next;
        }

        return decoded.Contains("://", StringComparison.Ordinal) ||
               decoded.Contains("//", StringComparison.Ordinal) ||
               decoded.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
               decoded.Contains('\\')
            ? replacement
            : value;
    }

    /// <summary>
    /// A source's message as part of an alert that leaves the app: one line, of limited length, with no link. Null when
    /// nothing may be repeated.
    /// </summary>
    public static string? ForAlert(string? value)
    {
        if (string.IsNullOrWhiteSpace(WithoutLinks(value))) return null;

        var line = new StringBuilder();
        foreach (var rune in value!.EnumerateRunes())
        {
            if (line.Length + rune.Utf16SequenceLength > MaxAlertLength) break;
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
            }
            else if (Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
            {
                line.Append(rune.ToString());
            }
        }

        // Removing hidden characters may have joined a link together, so the finished line is checked too.
        var text = WithoutLinks(line.ToString().TrimEnd('.', ' '));
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
