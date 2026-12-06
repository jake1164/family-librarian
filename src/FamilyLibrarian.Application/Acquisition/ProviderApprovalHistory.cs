using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Concurrency;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Acquisition;
using FamilyLibrarian.Domain.Audit;

namespace FamilyLibrarian.Application.Acquisition;

public interface IProviderJobEventStore
{
    Task<IReadOnlySet<string>> ListRecordedEventIdsAsync(Guid providerAcquisitionJobId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProviderJobEventRecord>> ListForRequestAsync(Guid requestId, CancellationToken cancellationToken);

    void Add(ProviderJobEventRecord record);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Keeps a provider's record of a job's approvals in request history and the audit log, once each, including approvals
/// made in the provider's own interface. It records what the provider reported and decides nothing from it.
/// </summary>
public sealed class ProviderJobEventRecorder(IProviderJobEventStore store, IAuditWriter audit, IClock clock)
{
    private static readonly KeyedAsyncLock<Guid> JobLock = new();

    /// <summary>Records the events of a status not yet recorded. Safe to call from the poller and a command at once.</summary>
    public async Task RecordAsync(
        ProviderAcquisitionJob job, ExternalProviderJobStatus status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(status);
        if (status.Events is not { Count: > 0 } events)
        {
            return;
        }

        using var reservation = await JobLock.AcquireAsync(job.Id, cancellationToken);
        var known = await store.ListRecordedEventIdsAsync(job.Id, cancellationToken);
        var fresh = events.Where(entry => !known.Contains(entry.Id)).DistinctBy(entry => entry.Id).ToArray();
        if (fresh.Length == 0)
        {
            return;
        }

        foreach (var entry in fresh)
        {
            store.Add(new ProviderJobEventRecord(
                job.Id, job.RequestId, job.RequestFormatId, job.ProviderId, entry.Id, entry.AtUtc, entry.Type, entry.Origin,
                entry.ActionId, entry.AllowsCost, entry.Acknowledged, entry.Cost?.State.ToString(), entry.Cost?.Summary,
                entry.ObservedCost?.State.ToString(), entry.ObservedCost?.Summary, entry.Warnings, entry.Message,
                clock.UtcNow, entry.ObservedCost?.ObservedAtUtc));
        }

        await store.SaveChangesAsync(cancellationToken);
        foreach (var entry in fresh)
        {
            // A system entry: the event happened at the provider, and an administrator's own choice has its own entry.
            await audit.WriteSystemAsync(
                AuditActions.ProviderJobEventRecorded, AuditSubjectTypes.ProviderInteraction, job.Id.ToString(),
                new
                {
                    job.Id, job.RequestId, job.RequestFormatId, job.ProviderId, EventId = entry.Id, entry.Type,
                    entry.Origin, entry.ActionId, entry.AllowsCost, entry.Acknowledged,
                    ShownCost = entry.Cost?.Summary, ObservedCost = entry.ObservedCost?.Summary, entry.Warnings,
                    entry.Message
                },
                cancellationToken);
        }
    }
}
