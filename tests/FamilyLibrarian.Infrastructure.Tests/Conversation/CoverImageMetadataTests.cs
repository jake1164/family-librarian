using System.Buffers.Binary;
using System.Text;
using FamilyLibrarian.Application.Conversation;

namespace FamilyLibrarian.Infrastructure.Tests.Conversation;

/// <summary>PHOTO-ID-1: embedded details are removed from a photo and the picture itself is left alone.</summary>
[TestClass]
public sealed class CoverImageMetadataTests
{
    private const string Private = "51.5007N-0.1246W";

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static bool Contains(byte[] bytes, string text) => Encoding.Latin1.GetString(bytes).Contains(text, StringComparison.Ordinal);

    private static byte[] Segment(byte marker, byte[] content) =>
        [0xFF, marker, (byte)((content.Length + 2) >> 8), (byte)(content.Length + 2), .. content];

    private static byte[] Exif(bool little, ushort rotation)
    {
        var tiff = new byte[26];
        Ascii(little ? "II" : "MM").CopyTo(tiff, 0);
        void Put16(int at, ushort value)
        {
            if (little) BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at), value);
            else BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(at), value);
        }

        Put16(2, 42);
        tiff[little ? 4 : 7] = 8;
        Put16(8, 1);
        Put16(10, 0x0112);
        Put16(12, 3);
        tiff[little ? 14 : 17] = 1;
        Put16(18, rotation);
        return [.. Ascii("Exif\0\0"), .. tiff, .. Ascii(Private)];
    }

    // Includes a stuffed FF and a restart marker, which are pixel data rather than the end of it.
    private static readonly byte[] Pixels = [1, 2, 0xFF, 0x00, 3, 0xFF, 0xD0, 4];
    private static readonly byte[] Jfif = Segment(0xE0, [.. Ascii("JFIF\0"), 1, 1, 0, 0, 1, 0, 1, 0, 0]);
    private static readonly byte[] Icc = Segment(0xE2, [.. Ascii("ICC_PROFILE\0"), 1, 1, 9]);
    private static readonly byte[] Adobe = Segment(0xEE, [.. Ascii("Adobe"), 0, 100, 0, 0, 0, 0, 1]);
    private static readonly byte[] Tables = Segment(0xDB, new byte[65]);
    private static readonly byte[] Frame = Segment(0xC2, [8, 4, 0, 3, 0, 1, 1, 0x11, 0]);
    private static readonly byte[] Scan = [.. Segment(0xDA, [1, 1, 0, 0, 0x3F, 0]), .. Pixels];

    [TestMethod]
    public void AJpegKeepsEverythingADecoderNeedsAndNothingElse()
    {
        byte[] photo =
        [
            0xFF, 0xD8, .. Jfif, .. Segment(0xE1, Exif(true, 1)), .. Segment(0xE1, Ascii("http://ns.adobe.com/xap/1.0/\0" + Private)), .. Icc,
            .. Segment(0xE2, Ascii("MPF\0" + Private)), .. Segment(0xED, Ascii(Private)), .. Adobe, .. Segment(0xFE, Ascii(Private)),
            .. Tables, .. Frame, .. Scan, .. Tables, .. Scan, 0xFF, 0xD9,
            // A phone's second picture, after the end of the first.
            0xFF, 0xD8, .. Segment(0xE1, Exif(true, 6)), 0xFF, 0xD9
        ];

        var stripped = CoverImageMetadata.Strip(photo, "image/jpeg");

        CollectionAssert.AreEqual((byte[])[0xFF, 0xD8, .. Jfif, .. Icc, .. Adobe, .. Tables, .. Frame, .. Scan, .. Tables, .. Scan, 0xFF, 0xD9], stripped);
        CollectionAssert.AreEqual(stripped, CoverImageMetadata.Strip(stripped, "image/jpeg"), "Nothing more to remove.");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ARotatedJpegKeepsItsRotationAndNoOtherDetail(bool little)
    {
        byte[] photo = [0xFF, 0xD8, .. Segment(0xE1, Exif(little, 6)), .. Tables, .. Frame, .. Scan, 0xFF, 0xD9];

        var stripped = CoverImageMetadata.Strip(photo, "image/jpeg");

        Assert.IsFalse(Contains(stripped, Private));
        Assert.HasCount(36 + 2 + Tables.Length + Frame.Length + Scan.Length + 2, stripped);
        CollectionAssert.AreEqual((byte[])[0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0], stripped[22..34]);
        CollectionAssert.AreEqual(stripped, CoverImageMetadata.Strip(stripped, "image/jpeg"), "What is written can be read back.");
    }

    [TestMethod]
    public void APngLosesTextAndExifChunks()
    {
        static byte[] Chunk(string type, byte[] data)
        {
            var bytes = new byte[data.Length + 12];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)data.Length);
            Ascii(type).CopyTo(bytes, 4);
            data.CopyTo(bytes, 8);
            return bytes;
        }

        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        byte[] photo =
        [
            .. signature, .. Chunk("IHDR", new byte[13]), .. Chunk("sRGB", [0]), .. Chunk("tEXt", Ascii(Private)), .. Chunk("eXIf", Ascii(Private)),
            .. Chunk("IDAT", [1, 2, 3]), .. Chunk("iTXt", Ascii(Private)), .. Chunk("IEND", []), .. Ascii(Private)
        ];

        CollectionAssert.AreEqual(
            (byte[])[.. signature, .. Chunk("IHDR", new byte[13]), .. Chunk("sRGB", [0]), .. Chunk("IDAT", [1, 2, 3]), .. Chunk("IEND", [])],
            CoverImageMetadata.Strip(photo, "image/png"));
    }

    [TestMethod]
    public void AWebPLosesItsExifAndXmpAndStillStatesItsOwnSize()
    {
        static byte[] Chunk(string type, byte[] data)
        {
            var bytes = new byte[8 + data.Length + (data.Length % 2)];
            Ascii(type).CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)data.Length);
            data.CopyTo(bytes, 8);
            return bytes;
        }

        byte[] photo =
        [
            .. Ascii("RIFF\0\0\0\0WEBP"), .. Chunk("VP8X", [0x3C, 0, 0, 0, 9, 0, 0, 9, 0, 0]), .. Chunk("ICCP", [1, 2, 3]),
            .. Chunk("VP8 ", [4, 5, 6]), .. Chunk("EXIF", Ascii(Private)), .. Chunk("XMP ", Ascii(Private))
        ];
        byte[] parts = [.. Chunk("VP8X", [0x30, 0, 0, 0, 9, 0, 0, 9, 0, 0]), .. Chunk("ICCP", [1, 2, 3]), .. Chunk("VP8 ", [4, 5, 6])];

        CollectionAssert.AreEqual(
            (byte[])[.. Ascii("RIFF"), (byte)(parts.Length + 4), 0, 0, 0, .. Ascii("WEBP"), .. parts], CoverImageMetadata.Strip(photo, "image/webp"));
    }

    [TestMethod]
    public void ACutOrCorruptPictureNeverFailsAndNeverPassesOnWhatItCannotRead()
    {
        byte[] jpeg = [0xFF, 0xD8, .. Jfif, .. Segment(0xE1, Exif(false, 8)), .. Tables, .. Frame, .. Scan, 0xFF, 0xD9];
        var random = new Random(7);
        foreach (var type in new[] { "image/jpeg", "image/png", "image/webp" })
        {
            for (var length = 12; length <= jpeg.Length; length++)
            {
                Assert.IsFalse(Contains(CoverImageMetadata.Strip(jpeg[..length], type), Private), $"{type} {length}");
            }

            for (var round = 0; round < 2_000; round++)
            {
                var damaged = (byte[])jpeg.Clone();
                for (var change = 0; change < 6; change++) damaged[random.Next(2, damaged.Length)] = (byte)random.Next(256);
                CoverImageMetadata.Strip(damaged, type);
            }
        }
    }
}
