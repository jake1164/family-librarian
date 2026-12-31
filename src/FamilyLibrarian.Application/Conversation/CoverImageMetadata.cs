using System.Buffers.Binary;

namespace FamilyLibrarian.Application.Conversation;

/// <summary>
/// Removes embedded details (location, camera, comments, extra pictures) from a photo before a model sees it. It copies only the
/// parts a decoder needs, so an unknown part is dropped rather than passed on, and nothing after a broken structure is kept. The
/// one detail carried over is a JPEG's rotation, without which a phone photo arrives on its side.
/// </summary>
public static class CoverImageMetadata
{
    private static readonly string[] PngColorChunks = ["tRNS", "gAMA", "cHRM", "sRGB", "iCCP"];
    private static readonly string[] WebPChunks = ["VP8 ", "VP8L", "VP8X", "ALPH", "ICCP"];

    /// <param name="mimeType">The type read from the bytes by <see cref="CoverImageInspector"/>.</param>
    public static byte[] Strip(byte[] image, string mimeType)
    {
        ArgumentNullException.ThrowIfNull(image);
        using var output = new MemoryStream(image.Length);
        switch (mimeType)
        {
            case "image/jpeg": StripJpeg(image, output); break;
            case "image/png": StripPng(image, output); break;
            case "image/webp": return StripWebP(image, output);
            default: throw new ArgumentOutOfRangeException(nameof(mimeType));
        }

        return output.ToArray();
    }

    private static void StripJpeg(ReadOnlySpan<byte> bytes, MemoryStream output)
    {
        output.Write([0xFF, 0xD8]);
        var position = 2;
        var rotationWritten = false;
        while (position + 4 <= bytes.Length && bytes[position] == 0xFF)
        {
            var marker = bytes[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }

            if (marker == 0xD9) break;
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                position += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(position + 2)..]);
            if (length < 2 || position + 2 + length > bytes.Length) break;
            var segment = bytes.Slice(position, 2 + length);
            var content = segment[4..];
            var keep = marker switch
            {
                0xE0 => content.StartsWith("JFIF\0"u8),
                0xE2 => content.StartsWith("ICC_PROFILE\0"u8),
                0xEE => content.StartsWith("Adobe"u8),
                (>= 0xE1 and <= 0xEF) or 0xFE => false,
                _ => true
            };
            if (keep)
            {
                output.Write(segment);
            }
            else if (marker == 0xE1 && !rotationWritten && ReadRotation(content) is { } rotation)
            {
                output.Write(
                [
                    0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
                    (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1,
                    0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, rotation, 0, 0,
                    0, 0, 0, 0
                ]);
                rotationWritten = true;
            }

            position += segment.Length;
            if (marker != 0xDA) continue;

            // Compressed pixels follow a scan header and run until the next real marker.
            var start = position;
            while (position < bytes.Length &&
                   !(position + 1 < bytes.Length && bytes[position] == 0xFF && bytes[position + 1] is not (0x00 or 0xFF or (>= 0xD0 and <= 0xD7))))
            {
                position++;
            }

            output.Write(bytes[start..position]);
        }

        // Anything after the picture ends is dropped: phones append further pictures there, with details of their own.
        output.Write([0xFF, 0xD9]);
    }

    /// <summary>The Exif rotation (2 to 8), or null when there is none to carry over.</summary>
    private static byte? ReadRotation(ReadOnlySpan<byte> content)
    {
        if (!content.StartsWith("Exif\0\0"u8)) return null;
        var tiff = content[6..];
        if (tiff.Length < 8) return null;
        var little = tiff.StartsWith("II"u8);
        if (!little && !tiff.StartsWith("MM"u8)) return null;

        var directory = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (directory > tiff.Length - 2) return null;
        var entries = tiff[(int)directory..];
        var count = Read16(entries, little);
        entries = entries[2..];
        for (var index = 0; index < count && entries.Length >= 12; index++, entries = entries[12..])
        {
            if (Read16(entries, little) != 0x0112) continue;
            var value = Read16(entries[8..], little);
            return Read16(entries[2..], little) == 3 && value is >= 2 and <= 8 ? (byte)value : null;
        }

        return null;
    }

    private static ushort Read16(ReadOnlySpan<byte> bytes, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);

    private static void StripPng(ReadOnlySpan<byte> bytes, MemoryStream output)
    {
        output.Write(bytes[..8]);
        var position = 8;
        while (position + 12 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(bytes[position..]);
            if (length > bytes.Length - position - 12) return;
            var chunk = bytes.Slice(position, (int)length + 12);
            var type = System.Text.Encoding.ASCII.GetString(chunk.Slice(4, 4));
            // An upper-case first letter marks a chunk no decoder can do without.
            if (char.IsAsciiLetterUpper(type[0]) || PngColorChunks.Contains(type)) output.Write(chunk);
            if (type == "IEND") return;
            position += chunk.Length;
        }
    }

    private static byte[] StripWebP(ReadOnlySpan<byte> bytes, MemoryStream output)
    {
        output.Write(bytes[..12]);
        var position = 12;
        while (position + 8 <= bytes.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(position + 4)..]);
            if (size > bytes.Length - position - 8) break;
            var data = bytes.Slice(position + 8, (int)size);
            var type = System.Text.Encoding.ASCII.GetString(bytes.Slice(position, 4));
            if (WebPChunks.Contains(type))
            {
                output.Write(bytes.Slice(position, 8));
                if (type == "VP8X" && data.Length > 0)
                {
                    // Only "has a color profile" and "has transparency" still hold.
                    output.WriteByte((byte)(data[0] & 0x30));
                    output.Write(data[1..]);
                }
                else
                {
                    output.Write(data);
                }

                if (size % 2 == 1) output.WriteByte(0);
            }

            position += 8 + (int)size + (int)(size % 2);
        }

        var result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }
}
