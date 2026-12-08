using FamilyLibrarian.Application.Providers;

namespace FamilyLibrarian.Application.Matching;

/// <summary>The people a work credits as its authors, with the primary author first.</summary>
public static class CreditedAuthors
{
    /// <summary>An unstated role is authorship; a narrator, translator or editor is not an author.</summary>
    public static bool IsAuthorRole(string? role) => string.IsNullOrWhiteSpace(role) ||
        role.Trim().ToUpperInvariant() is "AUTHOR" or "COAUTHOR" or "CO-AUTHOR";

    public static IReadOnlyList<string> Names(string? primaryAuthor, IReadOnlyList<BookAuthor>? authors) =>
        new[] { primaryAuthor }
            .Concat((authors ?? []).Where(author => IsAuthorRole(author.Role)).Select(author => author.Name))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
