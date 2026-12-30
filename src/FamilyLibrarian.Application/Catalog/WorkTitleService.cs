using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Requests;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Application.Catalog;

/// <summary>
/// An administrator's correction of a saved book's title. A saved provider record is never read again, so a title that
/// came in wrong (one printing's packaging, for example) stays wrong until someone changes it here.
/// </summary>
public sealed class WorkTitleService(
    ICatalogRepository catalog,
    IRequestRepository requests,
    IAuditWriter audit,
    IClock clock)
{
    public const int MaximumTitleLength = 1000;

    /// <summary>False when there is no such book to rename.</summary>
    public async Task<bool> RenameAsync(Guid workId, string title, CancellationToken cancellationToken)
    {
        var work = await catalog.GetWorkAsync(workId, cancellationToken);
        if (work is null || work.IsRetired)
        {
            return false;
        }

        var previous = work.CanonicalTitle;
        var now = clock.UtcNow;
        if (!work.Rename(title, now))
        {
            return true;
        }

        var waiting = await requests.ListForManualRecheckAsync(RequestStatus.PendingAcquisition, null, cancellationToken);
        foreach (var request in waiting.Where(request => request.WorkId == workId))
        {
            request.SearchAgain(now);
        }

        await catalog.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(
            "catalog.work_title_changed", "work", workId.ToString(),
            new { From = previous, To = work.CanonicalTitle }, cancellationToken);
        return true;
    }
}
