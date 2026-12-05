using FamilyLibrarian.Application.Formatting;

namespace FamilyLibrarian.Infrastructure.Tests.Formatting;

/// <summary>
/// The server-side size convention: binary units, named as such. The identical table runs against the browser copy in
/// <c>FamilyLibrarian.Web.Client.Tests.BinarySizeTests</c>; change both together.
/// </summary>
[TestClass]
public sealed class BinarySizeTests
{
    [TestMethod]
    [DataRow(0L, "0 bytes")]
    [DataRow(1L, "1 byte")]
    [DataRow(1_023L, "1023 bytes")]
    [DataRow(1_024L, "1 KiB")]
    [DataRow(1_536L, "1.5 KiB")]
    [DataRow(1_048_575L, "1 MiB")]
    [DataRow(1_048_576L, "1 MiB")]
    [DataRow(79_272_345L, "75.6 MiB")]
    [DataRow(1_073_741_823L, "1 GiB")]
    [DataRow(1_073_741_824L, "1 GiB")]
    [DataRow(1_610_612_736L, "1.5 GiB")]
    [DataRow(1_099_511_627_776L, "1 TiB")]
    [DataRow(long.MaxValue, "8388608 TiB")]
    [DataRow(-5L, "0 bytes")]
    public void SizesUseBinaryUnitsAndNeverRoundUpToAnUnreadableBoundary(long bytes, string expected) =>
        Assert.AreEqual(expected, BinarySize.Format(bytes));

    [TestMethod]
    public void TheExampleFromTheReleasePlanIsAboutSeventyFivePointSixMebibytes() =>
        Assert.AreEqual("75.6 MiB", BinarySize.Describe(79_272_345));

    [TestMethod]
    [DataRow(null)]
    [DataRow(0L)]
    [DataRow(-1L)]
    public void AMissingOrNonPositiveSizeIsUnknownNotZero(long? bytes) => Assert.IsNull(BinarySize.Describe(bytes));

    [TestMethod]
    public void ADescribedSizeMatchesTheFormattedOne() => Assert.AreEqual("4 KiB", BinarySize.Describe(4_096));
}
