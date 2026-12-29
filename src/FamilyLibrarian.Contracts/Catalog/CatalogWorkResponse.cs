using FamilyLibrarian.Contracts.Policy;

namespace FamilyLibrarian.Contracts.Catalog;

public sealed record CatalogWorkResponse(
    Guid Id,
    string Title,
    IReadOnlyList<CatalogWorkAuthorResponse> Authors,
    string? Description,
    string? CoverUrl,
    DateOnly? PublicationDate,
    IReadOnlyList<CatalogEditionResponse> Editions,
    IReadOnlyList<CatalogSeriesResponse> Series,
    IReadOnlyList<CatalogWorkSourceResponse> Sources)
{
    /// <summary>How much of <see cref="PublicationDate"/> was stated (Year, Month or Day); null is a legacy value of unknown precision.</summary>
    public string? PublicationDatePrecision { get; init; }

    /// <summary>What the date means (Original, EditionDerived or Unknown); null is a legacy value of unknown meaning.</summary>
    public string? PublicationDateBasis { get; init; }
}

/// <summary>An author as displayed on a resolved Work — unlike a raw search
/// candidate's plain name strings, this carries the catalog <c>Author</c>'s
/// id so it can be followed.</summary>
public sealed record CatalogWorkAuthorResponse(Guid Id, string Name);

public sealed record CatalogWorkSourceResponse(
    string ProviderId,
    string ExternalId,
    DateTimeOffset ObservedAtUtc);

public sealed record FulfillmentOptionResponse(
    string ProviderId,
    string ProviderResultId,
    string OptionKind,
    string AcquisitionMethod,
    string? ExternalActionUri,
    string? MatchBasis = null,
    bool RequiresLanguageConfirmation = false,
    bool IsPublicDomain = false,
    string? ReaderUri = null,
    string? CandidateTitle = null,
    string? CandidateFormat = null,
    string? Narrator = null,
    string? AdminInspectionUri = null);

public sealed record WorkFulfillmentOptionsResponse(
    IReadOnlyList<FulfillmentOptionResponse> Ebook,
    IReadOnlyList<FulfillmentOptionResponse> Audiobook,
    RecommendationResponse? EbookRecommendation = null,
    RecommendationResponse? AudiobookRecommendation = null,
    FormatReadinessResponse? EbookReadiness = null,
    FormatReadinessResponse? AudiobookReadiness = null,
    bool SourceSearchIncomplete = false);

/// <summary>
/// Whether a user may request this format right now — a null value means
/// readiness wasn't computed (e.g. an older client), not that it's unready.
/// </summary>
public sealed record FormatReadinessResponse(bool IsReady, string? Reason, bool IsEnabled = true);

/// <summary>
/// Which formats a requester may be offered. Independent of any Work, so a page
/// can show it before a search candidate has been saved to the catalog.
/// </summary>
public sealed record RequestFormatsResponse(
    FormatReadinessResponse Ebook,
    FormatReadinessResponse Audiobook);

/// <summary>
/// Site-root links for the CWA and Audiobookshelf destinations, for a plain
/// "open the library" navigation link rather than a per-book deep link. A
/// null entry means that destination isn't enabled or has no URL configured
/// — this is safe for any signed-in user, unlike the admin-only settings
/// responses it's derived from, since it carries only a URL.
/// </summary>
public sealed record ExternalLibraryLinksResponse(string? CwaUrl, string? AudiobookshelfUrl);
