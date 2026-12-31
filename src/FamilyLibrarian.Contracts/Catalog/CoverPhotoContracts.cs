namespace FamilyLibrarian.Contracts.Catalog;

/// <param name="Available">Whether a cover photo can be read right now. False hides the control; no reason is given to members.</param>
public sealed record CoverPhotoStatusResponse(bool Available);

/// <param name="Query">A search text the catalog has already answered, or null when the cover gave none.</param>
/// <param name="Message">What to tell the person when there is no query.</param>
public sealed record CoverPhotoResponse(string? Query, string? Message);
