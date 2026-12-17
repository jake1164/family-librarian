namespace FamilyLibrarian.Application.Requests;

/// <summary>Generic provider phase convention; unrelated to human interaction waits.</summary>
public static class ProviderJobPickup
{
    /// <summary>Family Librarian's own phase for a job the source finished whose files it has not been able to fetch.</summary>
    public const string FailedPhase = "collection-failed";

    public static bool HasFailed(string? phase) => string.Equals(phase, FailedPhase, StringComparison.Ordinal);
}

public static class ProviderJobPause
{
    public static bool IsPaused(string? phase) =>
        string.Equals(phase, "paused", StringComparison.OrdinalIgnoreCase) ||
        phase?.StartsWith("paused-", StringComparison.OrdinalIgnoreCase) == true;
}
