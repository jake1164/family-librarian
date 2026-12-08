using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

[TestClass]
public sealed class ExternalReleasePolicyTests
{
    [TestMethod]
    public void EbookWithNoReleaseEvidenceIsRejectedBeforeDownload()
    {
        var verdict = ExternalReleasePolicy.Evaluate(release: null, RequestMediaType.Ebook);

        Assert.IsTrue(verdict.IsRejected);
    }

    [TestMethod]
    public void AnEbookWithNoStatedFormatIsOnlyMissingADrmStatement()
    {
        var release = new ExternalProviderReleaseEvidence(
            "The Salt Road - Mara Quill", null, 1_846_000, null, null, null, null, null, [], null);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsFalse(verdict.IsRejected);
        Assert.AreEqual(ExternalReleasePolicy.UnknownDrmConfirmationReason, verdict.Reason);
    }

    [TestMethod]
    [DataRow("Mara Quill - The Salt Road (pdf)", true)]
    [DataRow("Mara Quill - The Salt Road (fb2)", false)]
    public void AFormatWrittenOnlyInTheReleaseNameIsStillHeldToTheAcceptedList(string name, bool rejected)
    {
        var release = new ExternalProviderReleaseEvidence(
            name, null, null, null, null, null, null, null, [], null, ExternalProviderDrmStatus.None);
        var assessment = DeterministicCandidateIdentityResolver.Assess(
            new BookIdentity("The Salt Road", "Mara Quill", []),
            new ExternalProviderCandidate("named-format", ExternalProviderWorkEvidence.Empty, Release: release));

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook, identityAssessment: assessment);

        Assert.AreEqual(rejected, verdict.IsRejected);
        Assert.AreEqual(!rejected, verdict.RequiresConfirmation);
    }

    [TestMethod]
    public void AnOrdinarySingleTitleReleaseIsAcceptable()
    {
        var release = new ExternalProviderReleaseEvidence(
            "Debt.of.Honor.RETAIL.EPUB", "epub", 1_452_821, IsCollection: false, PartCount: 1,
            IsSample: false, IsAbridged: null, IsUnabridged: null, QualityTags: ["retail"], AgeDays: null,
            DrmStatus: ExternalProviderDrmStatus.None);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsFalse(verdict.RequiresConfirmation);
    }

    [TestMethod]
    public void ACollectionRequiresConfirmation()
    {
        var release = new ExternalProviderReleaseEvidence(
            "Jack.Ryan.Omnibus", "epub", null, IsCollection: true, PartCount: 12,
            IsSample: false, IsAbridged: null, IsUnabridged: null, QualityTags: [], AgeDays: null);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsTrue(verdict.RequiresConfirmation);
        Assert.Contains("collection", verdict.Reason!, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void ASampleRequiresConfirmation()
    {
        var release = new ExternalProviderReleaseEvidence(
            "Preview", "epub", null, IsCollection: false, PartCount: 1,
            IsSample: true, IsAbridged: null, IsUnabridged: null, QualityTags: [], AgeDays: null);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsTrue(verdict.RequiresConfirmation);
    }

    [TestMethod]
    public void AnAbridgedAudiobookWithNoUnabridgedFlagRequiresConfirmation()
    {
        var release = new ExternalProviderReleaseEvidence(
            "Book (Abridged)", "m4b", null, IsCollection: false, PartCount: 1,
            IsSample: false, IsAbridged: true, IsUnabridged: false, QualityTags: [], AgeDays: null);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Audiobook);

        Assert.IsTrue(verdict.RequiresConfirmation);
    }

    [TestMethod]
    public void AnAbridgedEbookIsNotFlagged()
    {
        // Nothing downstream distinguishes abridged/unabridged ebook
        // editions yet -- the policy deliberately only acts on this for
        // Audiobook requests.
        var release = new ExternalProviderReleaseEvidence(
            "Book (Abridged)", "epub", null, IsCollection: false, PartCount: 1,
            IsSample: false, IsAbridged: true, IsUnabridged: false, QualityTags: [], AgeDays: null,
            ExternalProviderDrmStatus.None);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsFalse(verdict.RequiresConfirmation);
    }

    [TestMethod]
    public void AnEncryptedEbookIsRejectedBeforeDownload()
    {
        var release = new ExternalProviderReleaseEvidence(
            "Book.azw3", "azw3", 500_000, false, 1, false, null, null, [], null,
            ExternalProviderDrmStatus.Encrypted);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsTrue(verdict.IsRejected);
        StringAssert.Contains(verdict.Reason!, "DRM");
    }

    [TestMethod]
    public void UnknownDrmNeverEnablesAutomaticEbookAcquisition()
    {
        var release = new ExternalProviderReleaseEvidence(
            "Book.epub", "epub", 500_000, false, 1, false, null, null, [], null);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsFalse(verdict.IsRejected);
        Assert.IsTrue(verdict.RequiresConfirmation);
        StringAssert.Contains(verdict.Reason!, "DRM-free");
    }

    [TestMethod]
    public void PossibleEbookFormatsRequireReview()
    {
        var release = new ExternalProviderReleaseEvidence(
            "Book.docx", "docx", 500_000, false, 1, false, null, null, [], null,
            ExternalProviderDrmStatus.None);

        var verdict = ExternalReleasePolicy.Evaluate(release, RequestMediaType.Ebook);

        Assert.IsFalse(verdict.IsRejected);
        Assert.IsTrue(verdict.RequiresConfirmation);
    }
}
