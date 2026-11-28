using FamilyLibrarian.Application.Admission;
using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Infrastructure.Tests.Admission;

[TestClass]
public sealed class AcquisitionWorkflowGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static FakeAcquisitionLimitStore Store(int maximum)
    {
        var store = new FakeAcquisitionLimitStore { Settings = new AcquisitionControlSettings(Now) };
        SetMaximum(store, maximum);
        return store;
    }

    private static void SetMaximum(FakeAcquisitionLimitStore store, int maximum) =>
        store.Settings!.SetLimits(
            AcquisitionLimitValues.FactoryDefaults with { MaxConcurrentWorkflows = maximum }, "UTC", null, Now);

    private static Task<WorkflowStart> StartAsync(AcquisitionWorkflowGate gate, Guid formatId) =>
        gate.TryStartAsync(formatId, CancellationToken.None);

    [TestMethod]
    public async Task ManyWorkersAtOnceNeverExceedTheMaximum()
    {
        var store = Store(2);
        using var slots = new AcquisitionWorkflowSlots();

        var starts = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => StartAsync(new AcquisitionWorkflowGate(slots, store), Guid.NewGuid()))));

        Assert.AreEqual(2, starts.Count(start => start.Granted));
        Assert.IsTrue(starts.Where(start => !start.Granted).All(start => start.Block == WorkflowStartBlock.AtCapacity));
        foreach (var start in starts) start.Dispose();
        Assert.HasCount(0, slots.LeasedFormatIds);
    }

    [TestMethod]
    public async Task ARunningProviderJobHoldsASlotAndItsOwnFormatNeedsNoSecondOne()
    {
        var store = Store(1);
        var running = Guid.NewGuid();
        store.RunningJobFormats.Add(running);
        using var slots = new AcquisitionWorkflowSlots();
        var gate = new AcquisitionWorkflowGate(slots, store);

        using var other = await StartAsync(gate, Guid.NewGuid());
        using var same = await StartAsync(gate, running);

        Assert.AreEqual(WorkflowStartBlock.AtCapacity, other.Block);
        Assert.IsTrue(same.Granted);
        Assert.HasCount(1, await gate.ListActiveAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task LoweringTheMaximumStopsNewWorkUntilUsageFallsBelowIt()
    {
        var store = Store(3);
        var running = new[] { Guid.NewGuid(), Guid.NewGuid() };
        store.RunningJobFormats.UnionWith(running);
        using var slots = new AcquisitionWorkflowSlots();
        var gate = new AcquisitionWorkflowGate(slots, store);

        SetMaximum(store, 1);
        Assert.IsFalse(await gate.CanStartAnyAsync(CancellationToken.None));
        Assert.HasCount(2, await gate.ListActiveAsync(CancellationToken.None), "Nothing running is stopped.");

        store.RunningJobFormats.Remove(running[0]);
        Assert.IsFalse(await gate.CanStartAnyAsync(CancellationToken.None));
        store.RunningJobFormats.Remove(running[1]);
        Assert.IsTrue(await gate.CanStartAnyAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task APauseStopsNewWorkflowsButNotTheStepsInsideAStartedOne()
    {
        var store = Store(5);
        using var slots = new AcquisitionWorkflowSlots();
        var gate = new AcquisitionWorkflowGate(slots, store);
        var format = Guid.NewGuid();
        using var started = await StartAsync(gate, format);

        store.Settings!.SetProcessQueue(false, null, Now);

        using var step = await StartAsync(gate, format);
        using var unrelated = await StartAsync(gate, Guid.NewGuid());
        using var otherCaller = await StartAsync(new AcquisitionWorkflowGate(slots, store), format);
        Assert.IsTrue(step.Granted, "A later step of the same workflow continues.");
        Assert.AreEqual(WorkflowStartBlock.QueuePaused, unrelated.Block);
        Assert.AreEqual(WorkflowStartBlock.QueuePaused, otherCaller.Block);
    }

    [TestMethod]
    public async Task ASlotIsReleasedOnlyWhenTheOutermostStepEnds()
    {
        var store = Store(1);
        using var slots = new AcquisitionWorkflowSlots();
        var gate = new AcquisitionWorkflowGate(slots, store);
        var format = Guid.NewGuid();

        var outer = await StartAsync(gate, format);
        var inner = await StartAsync(gate, format);
        inner.Dispose();
        inner.Dispose();
        Assert.HasCount(1, slots.LeasedFormatIds);

        outer.Dispose();
        Assert.HasCount(0, slots.LeasedFormatIds);
    }
}
