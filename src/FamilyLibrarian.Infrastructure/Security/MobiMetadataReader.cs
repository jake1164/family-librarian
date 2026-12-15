using System.Buffers.Binary;
using System.Text;

namespace FamilyLibrarian.Infrastructure.Security;

/// <summary>
/// Reads the title, author and language a MOBI / AZW / AZW3 / PRC file declares about itself (PalmDB header, MOBI header,
/// optional EXTH block). Every offset is range-checked against a bounded prefix of the file, and hostile or truncated input
/// yields <see langword="null"/> rather than an exception.
/// </summary>
internal static class MobiMetadataReader
{
    /// <summary>Record 0 (headers and EXTH) sits at the start of the file; nothing later is needed.</summary>
    public const int MaxPrefixBytes = 1024 * 1024;

    private const int PalmDbHeaderLength = 78;
    private const int MaxExthRecords = 1_000;
    private const int MaxValueBytes = 1_024;

    public static async Task<EbookMetadata?> ReadAsync(Stream content, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxPrefixBytes];
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await content.ReadAsync(buffer.AsMemory(read), cancellationToken);
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        return Parse(buffer.AsSpan(0, read));
    }

    public static EbookMetadata? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < PalmDbHeaderLength + 8 || !data.Slice(60, 8).SequenceEqual("BOOKMOBI"u8) &&
            !data.Slice(60, 8).SequenceEqual("TEXtREAd"u8))
        {
            return null;
        }

        var recordCount = BinaryPrimitives.ReadUInt16BigEndian(data[76..]);
        if (recordCount == 0 || PalmDbHeaderLength + 8L > data.Length)
        {
            return null;
        }

        var start = BinaryPrimitives.ReadUInt32BigEndian(data[PalmDbHeaderLength..]);
        var end = recordCount > 1 && PalmDbHeaderLength + 16L <= data.Length
            ? BinaryPrimitives.ReadUInt32BigEndian(data[(PalmDbHeaderLength + 8)..])
            : (uint)data.Length;
        if (start >= data.Length || end <= start)
        {
            return null;
        }

        var record = data[(int)start..(int)Math.Min(end, (uint)data.Length)];
        if (record.Length < 132 || !record.Slice(16, 4).SequenceEqual("MOBI"u8))
        {
            return null;
        }

        var headerLength = BinaryPrimitives.ReadUInt32BigEndian(record[20..]);
        var encoding = BinaryPrimitives.ReadUInt32BigEndian(record[28..]);
        var text = encoding == 65001 ? Encoding.UTF8 : Encoding.Latin1;
        var titles = new List<string>();
        var creators = new List<string>();
        var languages = new List<string>();

        var nameOffset = BinaryPrimitives.ReadUInt32BigEndian(record[84..]);
        var nameLength = BinaryPrimitives.ReadUInt32BigEndian(record[88..]);
        var fullName = Decode(record, nameOffset, nameLength, text);

        var exthFlags = BinaryPrimitives.ReadUInt32BigEndian(record[128..]);
        var exthStart = 16L + headerLength;
        string? updatedTitle = null;
        if ((exthFlags & 0x40) != 0 && exthStart + 12 <= record.Length &&
            record.Slice((int)exthStart, 4).SequenceEqual("EXTH"u8))
        {
            var count = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(record[(int)(exthStart + 8)..]), MaxExthRecords);
            var position = exthStart + 12;
            for (var i = 0; i < count && position + 8 <= record.Length; i++)
            {
                var type = BinaryPrimitives.ReadUInt32BigEndian(record[(int)position..]);
                var length = BinaryPrimitives.ReadUInt32BigEndian(record[(int)(position + 4)..]);
                if (length < 8 || position + length > record.Length)
                {
                    break;
                }

                var value = Decode(record, (uint)(position + 8), length - 8, text);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    switch (type)
                    {
                        case 100:
                            creators.Add(value);
                            break;
                        case 503:
                            updatedTitle ??= value;
                            break;
                        case 524:
                            languages.Add(value);
                            break;
                    }
                }

                position += length;
            }
        }

        // The updated title is what readers display; the PalmDB full name is the fallback.
        foreach (var title in new[] { updatedTitle, fullName })
        {
            if (!string.IsNullOrWhiteSpace(title))
            {
                titles.Add(title);
            }
        }

        return new EbookMetadata(titles, creators, languages);
    }

    private static string? Decode(ReadOnlySpan<byte> record, uint offset, uint length, Encoding encoding)
    {
        if (length == 0 || length > MaxValueBytes || (long)offset + length > record.Length)
        {
            return null;
        }

        return encoding.GetString(record.Slice((int)offset, (int)length)).Trim('\0', ' ', '\r', '\n', '\t');
    }
}
