using System.Globalization;
using FamilyLibrarian.Domain.Publishing;

namespace FamilyLibrarian.Application.Publishing;

/// <summary>One named publishing-readiness result. <see cref="Result"/> is Passed, Failed, Unverified or NotChecked.</summary>
public sealed record PublishingReadinessCheck(string Capability, string Result, string Detail);

/// <summary>
/// The four things "ready to publish" is made of, kept apart so one green check can never stand for all of them: reaching
/// Audiobookshelf with the token, opening the configured library, being allowed to upload, and an actual publish having
/// worked. The first three come from read-only tests; only a real delivery can speak for the fourth.
/// </summary>
public static class AudiobookshelfReadinessSummary
{
    public const string NotChecked = "NotChecked";

    public static IReadOnlyList<PublishingReadinessCheck> Build(
        PublishingCheckResult? connection,
        PublishingCheckResult? libraryAccess,
        PublishingCheckResult? uploadPermission,
        PublishingReadiness? testDetails,
        AudiobookshelfDeliveryOutcome? latestOutcome) =>
    [
        new PublishingReadinessCheck(
            "Connection and sign-in",
            Name(connection),
            testDetails?.ConnectionDetail ?? connection switch
            {
                PublishingCheckResult.Passed => "Audiobookshelf answered and accepted the API token.",
                PublishingCheckResult.Failed => "Audiobookshelf could not be reached, or it rejected the API token. See the last test message.",
                PublishingCheckResult.Unverified => "Not checked.",
                _ => "Run Test connection to check this."
            }),
        new PublishingReadinessCheck(
            "Library access",
            Name(libraryAccess),
            testDetails?.LibraryAccessDetail ?? libraryAccess switch
            {
                PublishingCheckResult.Passed => "The configured library was found.",
                PublishingCheckResult.Failed => "The configured library could not be opened. See the last test message.",
                PublishingCheckResult.Unverified => "Not checked: the connection test did not get as far as the library.",
                _ => "Run Test connection to check this."
            }),
        new PublishingReadinessCheck(
            "Upload permission",
            Name(uploadPermission),
            testDetails?.UploadPermissionDetail ?? uploadPermission switch
            {
                PublishingCheckResult.Passed => "The account's own permissions allow uploads (read, not tried: nothing was uploaded).",
                PublishingCheckResult.Failed =>
                    "The account does not have the Can Upload permission. In Audiobookshelf, enable it for the user that owns the API token.",
                PublishingCheckResult.Unverified =>
                    "Audiobookshelf did not state whether this account may upload, and nothing is uploaded to find out.",
                _ => "Run Test connection to check this."
            }),
        Publishing(latestOutcome)
    ];

    private static PublishingReadinessCheck Publishing(AudiobookshelfDeliveryOutcome? latest)
    {
        const string capability = "Publishing";
        if (latest is null)
        {
            return new PublishingReadinessCheck(
                capability, NotChecked, "Nothing has been published yet. Only a real publish can show this works end to end.");
        }

        var when = latest.AtUtc.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        return latest.Status switch
        {
            AudiobookshelfDeliveryStatus.Delivered => new PublishingReadinessCheck(
                capability, nameof(PublishingCheckResult.Passed), $"The most recent publish succeeded ({when})."),
            AudiobookshelfDeliveryStatus.Failed => new PublishingReadinessCheck(
                capability, nameof(PublishingCheckResult.Failed),
                $"The most recent publish failed ({when}). See Library Publishing for the reason and a Retry publishing action."),
            _ => new PublishingReadinessCheck(
                capability, nameof(PublishingCheckResult.Unverified),
                $"The most recent publish ({when}) may or may not have reached Audiobookshelf and is held for review in Library Publishing.")
        };
    }

    private static string Name(PublishingCheckResult? result) => result?.ToString() ?? NotChecked;
}
