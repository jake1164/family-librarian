using FamilyLibrarian.Contracts.Catalog;

namespace FamilyLibrarian.Web.Client.Catalog;

/// <summary>Picks the household's own copy out of a set of fulfillment options.</summary>
public static class LibraryCopy
{
    public static FulfillmentOptionResponse? Find(IReadOnlyList<FulfillmentOptionResponse>? options) =>
        options?.FirstOrDefault(option => option.OptionKind == "Owned");

    public static bool Any(CandidateAvailabilityResponse? copies) =>
        Find(copies?.Ebook) is not null || Find(copies?.Audiobook) is not null;
}
