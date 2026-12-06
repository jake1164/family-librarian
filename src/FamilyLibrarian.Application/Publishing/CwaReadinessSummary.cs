using System.Globalization;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>
/// What "CWA is ready to publish" is made of, kept apart so one green check can never stand for all of it: reaching the
/// ingest destination and signing in, opening the configured ingest folder, being allowed to add files, and an actual
/// publish having worked. The catalog (OPDS) is listed too, labelled as reading only, because a working catalog says
/// nothing about publishing. The first two come from read-only checks, write permission is Unverified until an
/// administrator asks for a write probe, and only a real publish can speak for the last.
/// </summary>
public static class CwaReadinessSummary
{
    public const string NotChecked = AudiobookshelfReadinessSummary.NotChecked;

    /// <param name="fresh">Details from a check that has just run; the saved status carries only the results.</param>
    public static IReadOnlyList<PublishingReadinessCheck> Build(CwaStatus status, PublishingReadiness? fresh = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        return
        [
            Connection(status.TransportMode, status.IngestConnectionResult, status.IngestHealth, fresh),
            Folder(status.IngestFolderAccessResult, status.IngestHealth, fresh),
            Write(status),
            Catalog(status),
            Publishing(status.LatestPublishOutcome)
        ];
    }

    /// <summary>
    /// The three ingest results of one unsaved test of the form's values, for the Test buttons that do not save. They have no
    /// saved state to describe, so nothing is said about the catalog or an earlier publish.
    /// </summary>
    public static IReadOnlyList<PublishingReadinessCheck> BuildForIngestTest(
        CwaTransportMode transportMode, PublishingReadiness? tested) =>
    [
        Connection(transportMode, tested?.Connection, null, tested),
        Folder(tested?.LibraryAccess, null, tested),
        new PublishingReadinessCheck(
            "Write permission",
            Name(tested?.UploadPermission),
            tested?.UploadPermissionDetail ?? "Run Test write access to check this.")
    ];

    private static PublishingReadinessCheck Connection(
        CwaTransportMode transportMode, PublishingCheckResult? result, CwaCapabilityHealth? health, PublishingReadiness? fresh)
    {
        const string capability = "Ingest connection and sign-in";
        var local = transportMode == CwaTransportMode.Local;
        return new PublishingReadinessCheck(capability, Name(result), fresh?.ConnectionDetail ?? result switch
        {
            PublishingCheckResult.Passed => local
                ? "A local folder needs no network connection or sign-in; reaching it is checked as folder access."
                : "Connected over SFTP and signed in. This does not show that files may be added.",
            PublishingCheckResult.Failed => FailureDetail(health, "The ingest destination could not be reached or rejected the sign-in."),
            PublishingCheckResult.Unverified => "Not checked: an earlier step did not get this far.",
            _ => "Run Test publishing setup to check this."
        });
    }

    private static PublishingReadinessCheck Folder(
        PublishingCheckResult? result, CwaCapabilityHealth? health, PublishingReadiness? fresh)
    {
        return new PublishingReadinessCheck("Ingest folder access", Name(result), fresh?.LibraryAccessDetail ?? result switch
        {
            PublishingCheckResult.Passed => "The configured ingest folder was found and its contents can be listed. This does not show that files may be added.",
            PublishingCheckResult.Failed => FailureDetail(health, "The configured ingest folder could not be opened."),
            PublishingCheckResult.Unverified => "Not checked: the connection test did not get as far as the folder.",
            _ => "Run Test publishing setup to check this."
        });
    }

    private static PublishingReadinessCheck Write(CwaStatus status)
    {
        const string capability = "Write permission";
        if (status.IngestWriteResult is { } result)
        {
            var when = status.IngestWriteTestedAtUtc is { } at ? Format(at) : "earlier";
            return new PublishingReadinessCheck(capability, result.ToString(), result switch
            {
                // A saved message on a passed probe is a cleanup warning: removal is claimed only when none was saved.
                PublishingCheckResult.Passed when !string.IsNullOrWhiteSpace(status.IngestWriteMessage) =>
                    $"The folder accepted a temporary file ({when}), so adding files is allowed, but its removal was not confirmed. {status.IngestWriteMessage}",
                PublishingCheckResult.Passed =>
                    $"The folder accepted a temporary file that was then removed ({when}). Only a real publish proves the whole path.",
                _ => status.IngestWriteMessage ?? "The write probe did not establish permission."
            });
        }

        // The read-only checks have run but nothing was written, so there is no evidence either way.
        return status.IngestConnectionResult is null
            ? new PublishingReadinessCheck(capability, NotChecked, "Run Test publishing setup first.")
            : new PublishingReadinessCheck(
                capability,
                nameof(PublishingCheckResult.Unverified),
                "Unverified. Family Librarian cannot read whether it may add files to the folder, and the automatic checks never " +
                "write to it. Use Test write access to find out; it writes a temporary file and removes it.");
    }

    private static PublishingReadinessCheck Catalog(CwaStatus status)
    {
        const string capability = "Catalog (OPDS) read";
        var health = status.OpdsHealth;
        if (health?.Succeeded is null)
        {
            return new PublishingReadinessCheck(
                capability, NotChecked, "Run Test saved OPDS to check this. It only reads the catalog.");
        }

        return health.Succeeded == true
            ? new PublishingReadinessCheck(
                capability,
                nameof(PublishingCheckResult.Passed),
                "The catalog answered and signed in. That lets Family Librarian find and verify books; it does not show that " +
                "publishing works.")
            : new PublishingReadinessCheck(
                capability,
                nameof(PublishingCheckResult.Failed),
                FailureDetail(health, "The catalog could not be read."));
    }

    private static PublishingReadinessCheck Publishing(CwaPublishOutcome? latest)
    {
        const string capability = "Publishing";
        if (latest is null)
        {
            return new PublishingReadinessCheck(
                capability, NotChecked, "Nothing has been published yet. Only a real publish can show this works end to end.");
        }

        var when = Format(latest.AtUtc);
        return latest.Status switch
        {
            LibraryImportStatus.Available => new PublishingReadinessCheck(
                capability, nameof(PublishingCheckResult.Passed),
                $"The most recent publish was found in the CWA catalog ({when})."),
            LibraryImportStatus.Failed => new PublishingReadinessCheck(
                capability, nameof(PublishingCheckResult.Failed),
                $"The most recent publish failed ({when}). See Library Publishing for the reason and what to do next."),
            _ => new PublishingReadinessCheck(
                capability, nameof(PublishingCheckResult.Unverified),
                $"The most recent publish ({when}) reached CWA's ingest folder, but CWA has not shown it in the catalog yet. " +
                "See Library Publishing.")
        };
    }

    private static string FailureDetail(CwaCapabilityHealth? health, string fallback) =>
        string.IsNullOrWhiteSpace(health?.Message) || health.Succeeded != false
            ? $"{fallback} See the last check message."
            : health.Message!;

    private static string Format(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static string Name(PublishingCheckResult? result) => result?.ToString() ?? NotChecked;
}
