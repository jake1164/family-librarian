using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Application.Admission;

/// <summary>
/// The workflow slots held by work running inside this process: searching, a built-in download and its staging. Work an
/// external provider is doing is held by its durable job row instead, so it survives a restart; these leases end with the
/// process, together with the work they cover. This coordinates one application host, like the other in-process locks.
/// </summary>
public sealed class AcquisitionWorkflowSlots : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, int> _leases = [];

    internal SemaphoreSlim Gate { get; } = new(1, 1);

    public IReadOnlyCollection<Guid> LeasedFormatIds
    {
        get
        {
            lock (_sync)
            {
                return _leases.Keys.ToArray();
            }
        }
    }

    internal void Add(Guid formatId)
    {
        lock (_sync)
        {
            _leases[formatId] = _leases.GetValueOrDefault(formatId) + 1;
        }
    }

    internal void Remove(Guid formatId)
    {
        lock (_sync)
        {
            if (!_leases.TryGetValue(formatId, out var count)) return;
            if (count <= 1) _leases.Remove(formatId);
            else _leases[formatId] = count - 1;
        }
    }

    public void Dispose() => Gate.Dispose();
}

public enum WorkflowStartBlock
{
    QueuePaused,
    AtCapacity
}

/// <summary>A granted slot (dispose to release it), or why none was granted.</summary>
public sealed class WorkflowStart : IDisposable
{
    private Action? _release;

    private WorkflowStart(Action? release, WorkflowStartBlock? block)
    {
        _release = release;
        Block = block;
    }

    public WorkflowStartBlock? Block { get; }

    public bool Granted => Block is null;

    public string Message => Block == WorkflowStartBlock.QueuePaused
        ? "The acquisition queue is paused. Nothing new is being started."
        : "Every acquisition workflow slot is in use. Try again when one finishes.";

    internal static WorkflowStart Lease(Action release) => new(release, null);

    internal static WorkflowStart Blocked(WorkflowStartBlock block) => new(null, block);

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}

/// <summary>
/// The only way an acquisition workflow starts. A slot belongs to one requested format, so every step and every part of an
/// audiobook set for that format share it. Pausing the queue or lowering the limit stops new slots only; nothing running is
/// interrupted. Scoped: a scope that already holds a format's slot may take it again for the steps inside that workflow.
/// </summary>
public sealed class AcquisitionWorkflowGate(AcquisitionWorkflowSlots slots, IAcquisitionLimitStore store)
{
    private readonly Dictionary<Guid, int> _held = [];

    public async Task<WorkflowStart> TryStartAsync(Guid requestFormatId, CancellationToken cancellationToken)
    {
        await slots.Gate.WaitAsync(cancellationToken);
        try
        {
            if (!_held.ContainsKey(requestFormatId))
            {
                var settings = await store.ReadSettingsAsync(cancellationToken);
                if (settings is { ProcessQueue: false })
                {
                    return WorkflowStart.Blocked(WorkflowStartBlock.QueuePaused);
                }

                var active = await ListActiveAsync(cancellationToken);
                if (!active.Contains(requestFormatId) && active.Count >= Maximum(settings))
                {
                    return WorkflowStart.Blocked(WorkflowStartBlock.AtCapacity);
                }
            }

            _held[requestFormatId] = _held.GetValueOrDefault(requestFormatId) + 1;
            slots.Add(requestFormatId);
            return WorkflowStart.Lease(() => Release(requestFormatId));
        }
        finally
        {
            slots.Gate.Release();
        }
    }

    /// <summary>Whether the queue is paused: nothing new starts.</summary>
    public async Task<bool> IsPausedAsync(CancellationToken cancellationToken) =>
        await store.ReadSettingsAsync(cancellationToken) is { ProcessQueue: false };

    /// <summary>Whether work in this process holds the format right now: a search, a download or staging.</summary>
    public bool IsLeased(Guid requestFormatId) => slots.LeasedFormatIds.Contains(requestFormatId);

    /// <summary>Whether a workflow for a new format could start now, so a background pass can skip work cheaply.</summary>
    public async Task<bool> CanStartAnyAsync(CancellationToken cancellationToken)
    {
        var settings = await store.ReadSettingsAsync(cancellationToken);
        return settings is not { ProcessQueue: false } &&
            (await ListActiveAsync(cancellationToken)).Count < Maximum(settings);
    }

    /// <summary>The formats holding a slot: a queued or running provider job, or work running in this process.</summary>
    public async Task<IReadOnlyCollection<Guid>> ListActiveAsync(CancellationToken cancellationToken)
    {
        var active = (await store.ListFormatIdsWithRunningJobsAsync(cancellationToken)).ToHashSet();
        active.UnionWith(slots.LeasedFormatIds);
        return active;
    }

    private static int Maximum(AcquisitionControlSettings? settings) =>
        settings?.Limits.MaxConcurrentWorkflows ?? AcquisitionLimitValues.FactoryDefaults.MaxConcurrentWorkflows;

    private void Release(Guid requestFormatId)
    {
        if (_held.GetValueOrDefault(requestFormatId) <= 1) _held.Remove(requestFormatId);
        else _held[requestFormatId]--;
        slots.Remove(requestFormatId);
    }
}
