namespace FamilyLibrarian.Contracts.Requests;

/// <summary>Administrator only: the delivered formats of one request that turned out to be the wrong book.</summary>
public sealed record ReplaceWrongCopyRequest(IReadOnlyList<Guid> FormatIds);

/// <summary>Administrator only: a delivered copy of a book that belongs to someone else's request.</summary>
public sealed record DeliveredForOthersResponse(Guid RequestId, string MediaType);
