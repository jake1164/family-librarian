using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Acquisition;

/// <summary>
/// An approved provider job keeps other automatic downloads of its requested format waiting (docs/04 §8c), so an
/// approval, and whatever the administrator did to make the copy eligible, is not wasted on a competing copy. This is
/// coordination through the jobs that already exist, not a reservation system: some competing copies cannot be
/// prevented (a manual import, or a copy that reaches the library from outside).
/// </summary>
public static class ProviderFormatHolds
{
    public const string HeldMessage =
        "Another copy of this format has been approved for download. Nothing else starts until that ends.";

    /// <summary>What a provider's report means for the hold; null when it says nothing about approvals.</summary>
    public static (ProviderJobFormatHold Hold, DateTimeOffset? ExpiresAtUtc)? From(ExternalProviderJobStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (status.Authorization is not { } authorization)
        {
            return null;
        }

        var hold = authorization.State switch
        {
            ProviderAuthorizationState.Active => ProviderJobFormatHold.Approved,
            ProviderAuthorizationState.Uncertain => ProviderJobFormatHold.Unconfirmed,
            // Once handed over, a queued or running job already counts as a download in progress. In any other state
            // (finished at the provider but not yet received here, or waiting again) the download is still outstanding.
            ProviderAuthorizationState.Submitted => status.State is ProviderAcquisitionJobLifecycleState.Queued
                or ProviderAcquisitionJobLifecycleState.Running
                    ? ProviderJobFormatHold.None
                    : ProviderJobFormatHold.Unconfirmed,
            _ => ProviderJobFormatHold.None
        };

        return (hold, authorization.ExpiresAtUtc);
    }

    public static void Apply(ProviderAcquisitionJob job, ExternalProviderJobStatus status, DateTimeOffset atUtc)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(status);
        job.RecordApprovalHold(ProviderApprovalTerms.HoldKind(status.Authorization), atUtc);
        if (From(status) is { } report)
        {
            job.RecordFormatHold(report.Hold, report.ExpiresAtUtc, atUtc);
        }
        else if (job.FormatHold == ProviderJobFormatHold.Unconfirmed)
        {
            // Held while an approval's outcome was unknown. A provider that reports no authorization at all cannot have
            // applied one.
            job.RecordFormatHold(ProviderJobFormatHold.None, null, atUtc);
        }
    }

    /// <summary>Whether a report not yet saved to a job would hold its format.</summary>
    public static bool WouldHold(ExternalProviderJobStatus status, DateTimeOffset atUtc) =>
        From(status) is { } report &&
        (report.Hold == ProviderJobFormatHold.Unconfirmed ||
         report.Hold == ProviderJobFormatHold.Approved && (report.ExpiresAtUtc is null || report.ExpiresAtUtc > atUtc));

    /// <summary>Whether any recorded approval holds this format, for the background passes.</summary>
    public static async Task<bool> IsHeldAsync(
        IProviderAcquisitionJobStore jobs, Guid requestFormatId, DateTimeOffset atUtc,
        CancellationToken cancellationToken) =>
        (await jobs.ListActiveForFormatAsync(requestFormatId, cancellationToken)).Any(job => job.HoldsFormat(atUtc));
}
