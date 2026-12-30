using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Infrastructure.Publishing;

public sealed class WorkLookup(AppDbContext database) : IWorkLookup
{
    public async Task<WorkSummary?> FindAsync(Guid workId, CancellationToken cancellationToken)
    {
        // Three independent collection navigations on one root -- split into
        // separate queries rather than one Cartesian-join SingleQuery (EF
        // Core warns on exactly this shape).
        var work = await database.Works
            .AsNoTracking()
            .AsSplitQuery()
            .Include(work => work.Authors).ThenInclude(workAuthor => workAuthor.Author)
            .Include(work => work.Editions)
            .Include(work => work.SeriesEntries).ThenInclude(seriesEntry => seriesEntry.Series)
            .FirstOrDefaultAsync(work => work.Id == workId, cancellationToken);
        if (work is null)
        {
            return null;
        }

        var orderedAuthors = work.Authors.OrderBy(author => author.Ordinal).ToArray();
        // FL has no "primary edition" concept -- the first one created is a
        // best-effort source for the fields that live only on an Edition,
        // not a per-format-authoritative choice.
        var firstEdition = work.Editions.OrderBy(edition => edition.CreatedAtUtc).FirstOrDefault();
        var authorNames = orderedAuthors.Select(workAuthor => workAuthor.Author.CanonicalName).ToArray();
        var alternateTitles = work.Editions
            .Select(edition => edition.Title?.Trim())
            .Where(title => !string.IsNullOrWhiteSpace(title) &&
                            !string.Equals(title, work.CanonicalTitle, StringComparison.Ordinal))
            .Cast<string>()
            .Where(title => AlternateWorkTitles.IsUsable(title, authorNames))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var language = firstEdition?.Language ?? "en";
        var sameLanguageTitles = alternateTitles
            .Where(title => work.Editions.Any(edition =>
                string.Equals(edition.Title?.Trim(), title, StringComparison.Ordinal) &&
                string.Equals(edition.Language, language, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        return new WorkSummary(
            work.Id,
            work.CanonicalTitle,
            orderedAuthors.FirstOrDefault()?.Author.CanonicalName,
            work.Editions.Where(edition => edition.Isbn13 != null).Select(edition => edition.Isbn13!).Distinct().ToArray(),
            orderedAuthors.Select(workAuthor => new BookAuthor(workAuthor.Author.CanonicalName, workAuthor.Role)).ToArray(),
            work.SeriesEntries.Select(entry => new BookSeries(entry.Series.Name, entry.PositionLabel)).ToArray(),
            firstEdition?.Language,
            firstEdition?.PublicationDate?.Year,
            firstEdition?.Publisher,
            alternateTitles,
            work.FirstPublicationDate,
            work.CatalogPageCount,
            work.CatalogAudioDurationSeconds,
            sameLanguageTitles);
    }
}
