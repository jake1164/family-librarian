using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Matching;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Providers;

/// <summary>
/// A candidate that requires approval (docs/04 §8c) must never be chosen by anything that downloads on its own,
/// however well it matches. The background passes drop it before choosing (covered by the host tests), and the download
/// itself refuses it (covered with the direct acquisition tests); this covers the one choice made while searching.
/// </summary>
[TestClass]
public sealed class ApprovalRequiredSelectionTests
{
    [TestMethod]
    public void ItNeverTakesTheStrictWinnersPlaceFromAnOrdinaryCandidate()
    {
        // Listed first, so that without the rule it would win and leave the ordinary copy with no confirmed basis.
        var selected = ExternalCandidateAvailabilityChecker.SelectOneStrictCandidate(
            [Option("a") with { RequiresApproval = true }, Option("b")], RequestMediaType.Ebook, exclusions: null);

        Assert.AreEqual(
            BookMatchBasis.StrictTitleAuthor, selected.Single(option => option.ProviderResultId == "b").MatchBasis);
    }

    [TestMethod]
    public void ABlockedCandidateNeverTakesTheStrictWinnersPlaceEither()
    {
        var blocked = Option("a") with
        {
            AcquisitionTerms = new ProviderCandidateAcquisition(false, ProviderCandidateAvailability.Blocked, "Policy.")
        };

        var selected = ExternalCandidateAvailabilityChecker.SelectOneStrictCandidate(
            [blocked, Option("b")], RequestMediaType.Ebook, exclusions: null);

        Assert.AreEqual(
            BookMatchBasis.StrictTitleAuthor, selected.Single(option => option.ProviderResultId == "b").MatchBasis);
    }

    private static FulfillmentOption Option(string id) => new(
        ProviderId: "example-source",
        ProviderResultId: id,
        WorkId: Guid.Empty,
        EditionId: null,
        MediaType: RequestMediaType.Ebook,
        OptionKind: OptionKind.DirectAcquisition,
        AcquisitionMethod: AcquisitionMethod.DirectDownload,
        Format: "epub",
        Language: "en",
        Quality: null,
        Availability: null,
        Cost: 0m,
        Currency: null,
        LicenseOrUsageStatus: null,
        DrmStatus: "none",
        ExternalActionUri: null,
        ProviderData: id,
        MatchBasis: BookMatchBasis.StrictTitleAuthor,
        Title: "The Salt Orchard",
        Author: "Corvin Hale");
}
