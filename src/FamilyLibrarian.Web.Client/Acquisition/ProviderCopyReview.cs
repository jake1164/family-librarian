using FamilyLibrarian.Contracts.Acquisition;

namespace FamilyLibrarian.Web.Client.Acquisition;

/// <summary>A copy that needs approval, opened for review before its source has been asked for anything.</summary>
public sealed record ProviderCopyDraft(
    Guid RequestFormatId,
    string MediaType,
    string ProviderId,
    string ProviderName,
    DateTimeOffset? SearchedAtUtc,
    SupervisedCandidateResponse Candidate);

/// <summary>Asks the approval card of a job to be opened and brought into view; the sequence makes a repeat count.</summary>
public sealed record ProviderCopyFocus(Guid JobId, int Sequence);

/// <summary>How the copies already chosen for a requested format limit its other copies. The host enforces it.</summary>
public static class ProviderCopyRules
{
    public const string Open = "Open";
    public const string AcknowledgeToStart = "AcknowledgeToStart";
    public const string Closed = "Closed";

    public static string Alternatives(IReadOnlyList<ProviderCopyResponse> copies, Guid requestFormatId)
    {
        var chosen = copies.Where(copy => copy.RequestFormatId == requestFormatId).Select(copy => copy.Alternatives).ToArray();
        return chosen.Contains(Closed) ? Closed : chosen.Contains(AcknowledgeToStart) ? AcknowledgeToStart : Open;
    }

    /// <summary>Whether this copy is still the chosen one, rather than the record of one that ended.</summary>
    public static bool IsActive(ProviderCopyResponse copy) =>
        copy.Stage is not ("Withdrawn" or "Ended" or "Failed" or "Blocked" or "NotUsed" or "Received");
}
