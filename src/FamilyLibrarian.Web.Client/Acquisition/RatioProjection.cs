using System.Globalization;
using FamilyLibrarian.Contracts.Providers;

namespace FamilyLibrarian.Web.Client.Acquisition;

/// <summary>
/// What a copy would do to the account's upload-to-download ratio if it counted. Arithmetic on the source's own totals,
/// for the administrator to read: it approves and blocks nothing.
/// </summary>
/// <param name="Warning">Set when the ratio would be below 1.0 afterwards.</param>
public sealed record RatioProjection(string Text, string? Warning = null)
{
    public static RatioProjection For(ProviderAccountResponse account, long sizeBytes)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Facts is not { UploadedBytes: { } uploaded and >= 0, DownloadedBytes: { } downloaded and >= 0 })
        {
            return new("Ratio after this copy is unknown: the source did not report upload and download totals.");
        }

        var after = uploaded / ((double)downloaded + sizeBytes);
        var before = downloaded == 0 ? "Unlimited" : Format(uploaded / (double)downloaded);
        var stale = account.Observation.State == "Stale" ? " These totals may be out of date." : "";
        return new(
            $"Ratio {before} → {Format(after)} if counted.{stale}",
            after < 1 ? "This would take the ratio below 1.0." : null);
    }

    // Cut, not rounded, so a ratio just under 1.0 never reads as 1.00.
    private static string Format(double ratio) =>
        (Math.Floor(ratio * 100) / 100).ToString("0.00", CultureInfo.InvariantCulture);
}
