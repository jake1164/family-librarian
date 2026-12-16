namespace FamilyLibrarian.Application.Matching;

/// <summary>
/// Recognizes the trailing <c>[ENG / MP3]</c> or <c>(ENG / M4B)</c> tag some sources append to a release name: a
/// bracketed group whose every slash-separated part is a known language or a known file format. That slash
/// separates two descriptors of one release, not two works, so it must not raise the combined-work warning.
/// </summary>
/// <remarks>
/// The recognition is structural and deliberately narrow. Only a bracketed group at the end of the name qualifies, every
/// part of it must be a language or format this code already knows, and it may name at most one language. A slash anywhere
/// else (<c>Title / Another Work [ENG / MP3]</c>), a group holding anything unrecognized (<c>[Part 1 / 2]</c>) and a
/// slash with no brackets keep their existing meaning. Callers still test the text that remains.
/// </remarks>
internal static class ReleaseLanguageFormatSuffix
{
    private const int MaxTagLength = 40;
    private const int MaxParts = 3;

    /// <summary>File formats a release name may state, spelled upper case.</summary>
    internal static readonly HashSet<string> Formats = new(StringComparer.Ordinal)
    {
        "EPUB", "EPUBC", "MOBI", "AZW", "AZW1", "AZW3", "AZW4", "KFX", "KF8", "PRC", "KEPUB",
        "FB2", "FBZ", "LIT", "PDB", "PDF", "RTF", "TXT", "DOC", "DOCX", "DJVU", "CBZ", "CBR",
        "M4B", "M4A", "MP3", "AAC", "OGG", "OGA", "OPUS", "FLAC", "WMA", "ALAC", "ZIP", "RAR", "7Z", "ISO"
    };

    /// <summary>
    /// The name without any trailing language/format tag. Other trailing bracketed groups (an edition or year) are kept
    /// in order. The name is returned unchanged when it ends in no such tag.
    /// </summary>
    internal static string Remove(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var rest = value.TrimEnd();
        var kept = new List<string>();
        var removed = false;
        while (TrySplitTrailingGroup(rest, out var head, out var inner, out var group))
        {
            if (IsLanguageFormatTag(inner, out _))
            {
                removed = true;
            }
            else
            {
                kept.Add(group);
            }

            rest = head.TrimEnd();
        }

        if (!removed)
        {
            return value;
        }

        kept.Reverse();
        return kept.Count == 0 ? rest : rest + " " + string.Join(' ', kept);
    }

    /// <summary>The language a trailing language/format tag states, as the release spells it; null when it states none.</summary>
    internal static string? TagLanguage(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var rest = value.TrimEnd();
        while (TrySplitTrailingGroup(rest, out var head, out var inner, out _))
        {
            if (IsLanguageFormatTag(inner, out var language) && language is not null)
            {
                return language;
            }

            rest = head.TrimEnd();
        }

        return null;
    }

    private static bool TrySplitTrailingGroup(string text, out string head, out string inner, out string group)
    {
        head = inner = group = string.Empty;
        if (text.Length < 3 || text[^1] is not (']' or ')'))
        {
            return false;
        }

        var open = text.LastIndexOf(text[^1] == ']' ? '[' : '(');
        if (open < 0)
        {
            return false;
        }

        inner = text[(open + 1)..^1];
        if (inner.AsSpan().IndexOfAny("[]()") >= 0)
        {
            return false;
        }

        head = text[..open];
        group = text[open..];
        return true;
    }

    private static bool IsLanguageFormatTag(string inner, out string? language)
    {
        language = null;
        if (inner.Length > MaxTagLength || !inner.Contains('/', StringComparison.Ordinal))
        {
            return false;
        }

        var parts = inner.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > MaxParts)
        {
            return false;
        }

        foreach (var part in parts)
        {
            // One part may list several formats ("EPUB MOBI").
            var words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && words.All(word => Formats.Contains(word.ToUpperInvariant())))
            {
                continue;
            }

            if (language is not null || !LanguageAcceptance.IsRecognized(part))
            {
                language = null;
                return false;
            }

            language = part;
        }

        return true;
    }
}
