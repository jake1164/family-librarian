using FamilyLibrarian.Domain.Acquisition;

namespace FamilyLibrarian.Domain.Tests.Acquisition;

[TestClass]
public sealed class ProviderJobEventRecordTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void WhatTheProviderSaidIsKeptAsGivenAndOnlyLimitedInLength()
    {
        var record = Record(
            type: new string('t', 200), message: new string('m', 2_000), warnings: ["one", new string('w', 5_000)]);

        Assert.AreEqual(ProviderJobEventRecord.MaximumShortLength, record.Type.Length);
        Assert.AreEqual(ProviderJobEventRecord.MaximumTextLength, record.Message!.Length);
        Assert.AreEqual("one", record.Warnings[0]);
        Assert.IsLessThanOrEqualTo(ProviderJobEventRecord.MaximumWarningsLength, record.WarningsText!.Length);
    }

    [TestMethod]
    public void WarningsAreOptionalAndBlankTextIsNotKept()
    {
        var record = Record(message: "   ");

        Assert.IsNull(record.WarningsText);
        Assert.IsEmpty(record.Warnings);
        Assert.IsNull(record.Message);
    }

    [TestMethod]
    public void AnEventNeedsItsJobRequestFormatAndOwnIdentifier()
    {
        Assert.ThrowsExactly<ArgumentException>(() => Record(job: Guid.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => Record(request: Guid.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => Record(eventId: " "));
        Assert.ThrowsExactly<ArgumentException>(() => Record(type: ""));
    }

    private static ProviderJobEventRecord Record(
        Guid? job = null, Guid? request = null, string eventId = "evt-1", string type = "approved", string? message = null,
        IReadOnlyList<string>? warnings = null) => new(
        job ?? Guid.NewGuid(), request ?? Guid.NewGuid(), Guid.NewGuid(), "example-source", eventId, Now, type, null, null,
        null, null, null, null, null, null, warnings ?? [], message, Now);
}
