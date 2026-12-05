using System.Globalization;

namespace FamilyLibrarian.Application.Formatting;

/// <summary>
/// The one way server-side text states a size in bytes: binary units, named as such (KiB, MiB, GiB, TiB), one decimal.
/// 79,272,345 bytes is 75.6 MiB. Wire and stored values stay exact bytes; this is for display only.
/// </summary>
/// <remarks>
/// <c>FamilyLibrarian.Web.Client.Formatting.BinarySize</c> implements the same convention for the browser, because the
/// client cannot reference this assembly. Change both together; each has the same table of boundary tests.
/// </remarks>
public static class BinarySize
{
    private static readonly string[] Units = ["KiB", "MiB", "GiB", "TiB"];

    /// <summary>A size for display, or null when the source gave none (missing, zero or negative is not a size).</summary>
    public static string? Describe(long? bytes) => bytes is > 0 ? Format(bytes.Value) : null;

    public static string Format(long bytes)
    {
        if (bytes < 1024)
        {
            var whole = Math.Max(bytes, 0);
            return whole == 1 ? "1 byte" : $"{whole.ToString(CultureInfo.InvariantCulture)} bytes";
        }

        var value = bytes / 1024d;
        var unit = 0;
        // Promote on the rounded value, so 1,048,575 bytes reads "1 MiB" and never "1024 KiB".
        while (Math.Round(value, 1, MidpointRounding.AwayFromZero) >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture)} {Units[unit]}";
    }
}
