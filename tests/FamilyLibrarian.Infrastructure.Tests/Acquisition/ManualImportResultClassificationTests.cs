using FamilyLibrarian.Application.Acquisition;

namespace FamilyLibrarian.Infrastructure.Tests.Acquisition;

/// <summary>
/// Which acquisition outcomes are a question or a refusal rather than a failure. Every outcome is listed, so adding one
/// forces a decision about whether the provider ledger may draw it as a red "Failed" row.
/// </summary>
[TestClass]
public sealed class ManualImportResultClassificationTests
{
    private static readonly ManualImportOutcome[] NotFailures =
    [
        ManualImportOutcome.Deferred,
        ManualImportOutcome.CompetingDownloadAcknowledgementRequired,
        ManualImportOutcome.LowConfidenceMatchConfirmationRequired,
        ManualImportOutcome.ReleaseConfirmationRequired,
        ManualImportOutcome.PolicyBlocked
    ];

    private static readonly ManualImportOutcome[] RecordedAsTheyHappened =
    [
        ManualImportOutcome.Success,
        ManualImportOutcome.Invalid,
        ManualImportOutcome.DuplicateDetected,
        ManualImportOutcome.WaitingForSecurityScanner,
        ManualImportOutcome.TransferInterrupted,
        ManualImportOutcome.AcquisitionInProgress
    ];

    [TestMethod]
    public void EveryOutcomeIsClassifiedDeliberately()
    {
        CollectionAssert.AreEquivalent(
            Enum.GetValues<ManualImportOutcome>(), NotFailures.Concat(RecordedAsTheyHappened).ToArray(),
            "A new ManualImportOutcome must be placed in one of the two lists above.");
    }

    [TestMethod]
    public void AConfirmationOrAPolicyRefusalIsNotRecordedAsAFailure()
    {
        Assert.IsTrue(ManualImportResult.LowConfidenceMatchConfirmationRequired().IsQuestionOrRefusalNotFailure);
        Assert.IsTrue(ManualImportResult.ReleaseConfirmationRequired("A sample.").IsQuestionOrRefusalNotFailure);
        Assert.IsTrue(ManualImportResult.CompetingDownloadAcknowledgementRequired().IsQuestionOrRefusalNotFailure);
        Assert.IsTrue(ManualImportResult.Deferred("No capacity.").IsQuestionOrRefusalNotFailure);
        Assert.IsTrue(ManualImportResult.PolicyBlocked("Not allowed.").IsQuestionOrRefusalNotFailure);
    }

    [TestMethod]
    public void AGenuineFailureIsStillRecorded()
    {
        Assert.IsFalse(ManualImportResult.Invalid("The provider sent an invalid response.").IsQuestionOrRefusalNotFailure);
        Assert.IsFalse(ManualImportResult.TransferInterrupted().IsQuestionOrRefusalNotFailure);
        Assert.IsFalse(ManualImportResult.WaitingForSecurityScanner().IsQuestionOrRefusalNotFailure);
        Assert.IsFalse(ManualImportResult.DuplicateDetected().IsQuestionOrRefusalNotFailure);
    }
}
