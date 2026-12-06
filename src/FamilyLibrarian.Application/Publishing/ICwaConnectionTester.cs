using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>
/// Probes CWA reachability without touching the real ingest workflow — never
/// routes a probe through <see cref="ICwaIngestTransport"/>, which targets the
/// actual watched folder with a real book filename.
/// </summary>
public interface ICwaConnectionTester
{
    Task<ConnectionTestOutcome> TestAsync(
        CwaSettings settings,
        CwaConnectionTestTarget target,
        CancellationToken cancellationToken);
}

public enum CwaConnectionTestTarget
{
    /// <summary>Reaches the ingest transport and opens the configured folder. Read-only: nothing is ever written.</summary>
    Ingest,
    Opds,

    /// <summary>The read-only ingest check and the OPDS check. Nothing is ever written.</summary>
    All,

    /// <summary>
    /// Writes a temporary file into the ingest folder and removes it again. Only an administrator's explicit request may
    /// use this: never saving, enabling, the periodic health check or opening the page.
    /// </summary>
    IngestWriteProbe
}
