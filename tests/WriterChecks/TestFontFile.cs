using System.Buffers.Binary;
using System.Text;

// Edit an in-memory copy of the pinned SFNT. Keep directory checksums correct
// so the registration tests can change one property of a real font at a time.
internal static class TestFontFile
{
    internal static int DirectoryEntry(byte[] font, string tag)
    {
        int count = U16(font, 4);
        for (int i = 0; i < count; i++)
        {
            int entry = 12 + i * 16;
            if (Encoding.ASCII.GetString(font, entry, 4) == tag) return entry;
        }
        throw new InvalidDataException($"Missing fixture table {tag}.");
    }

    internal static int Table(byte[] font, string tag) =>
        checked((int)U32(font, DirectoryEntry(font, tag) + 8));

    internal static byte[] Edit(byte[] original, Action<byte[]> change)
    {
        byte[] font = (byte[])original.Clone();
        change(font);
        int head = Table(font, "head");
        Put32(font, head + 8, 0);
        int count = U16(font, 4);
        for (int i = 0; i < count; i++)
        {
            int entry = 12 + i * 16;
            int offset = (int)U32(font, entry + 8);
            int length = (int)U32(font, entry + 12);
            Put32(font, entry + 4, Checksum(font, offset, length));
        }
        Put32(font, head + 8, unchecked(0xb1b0afbau - Checksum(font, 0, font.Length)));
        return font;
    }

    private static uint Checksum(byte[] bytes, int offset, int length)
    {
        uint sum = 0;
        for (int i = 0; i < length; i++)
            sum = unchecked(sum + ((uint)bytes[offset + i] << (24 - 8 * (i % 4))));
        return sum;
    }

    // Reuse Lato's optional GPOS storage for one sbix strike with a black pixel for glyph 3 (A).
    internal static byte[] WithBitmapStrike(byte[] lato) => Edit(lato, font =>
    {
        int table = Table(font, "GPOS");
        int entry = DirectoryEntry(font, "GPOS");
        int lastEntry = 12 + 16 * (U16(font, 4) - 1);
        Array.Copy(font, entry + 16, font, entry, lastEntry - entry);
        "sbix"u8.CopyTo(font.AsSpan(lastEntry));
        int glyphCount = U16(font, Table(font, "maxp") + 4);
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg==");
        int glyphDataOffset = 4 + 4 * (glyphCount + 1);
        int strikeLength = glyphDataOffset + 8 + png.Length;
        Put32(font, lastEntry + 8, (uint)table);
        Put32(font, lastEntry + 12, (uint)(12 + strikeLength));

        Put16(font, table, 1); // sbix version, flags, strike count and offset
        Put16(font, table + 2, 1);
        Put32(font, table + 4, 1);
        Put32(font, table + 8, 12);
        int strike = table + 12;
        Put16(font, strike, 12);
        Put16(font, strike + 2, 96);
        for (int i = 0; i <= glyphCount; i++)
            Put32(font, strike + 4 + i * 4, (uint)(i <= 3 ? glyphDataOffset : strikeLength));
        int glyphData = strike + glyphDataOffset;
        Put32(font, glyphData, 0); // x and y origins
        "png "u8.CopyTo(font.AsSpan(glyphData + 4));
        png.CopyTo(font, glyphData + 8);
    });

    internal static byte[] WithCmap(byte[] original, params (int Platform, int Encoding, byte[] Map)[] records) =>
        Edit(original, font =>
        {
            int start = Table(font, "cmap");
            int offset = 4 + records.Length * 8;
            Put16(font, start + 2, records.Length);
            for (int i = 0; i < records.Length; i++)
            {
                var (platform, encoding, map) = records[i];
                int entry = start + 4 + 8 * i;
                Put16(font, entry, platform);
                Put16(font, entry + 2, encoding);
                Put32(font, entry + 4, (uint)offset);
                map.CopyTo(font, start + offset);
                offset += map.Length;
            }
            Put32(font, DirectoryEntry(font, "cmap") + 12, (uint)offset);
        });

    // Each map has one character segment plus the required U+FFFF sentinel.
    internal static byte[] Map4(char character, int glyph, bool indirect = false)
    {
        byte[] map = new byte[indirect ? 34 : 32];
        Put16(map, 0, 4);
        Put16(map, 2, map.Length);
        Put16(map, 6, 4); // segCountX2
        Put16(map, 8, 4); // searchRange
        Put16(map, 10, 1); // entrySelector
        Put16(map, 14, character);
        Put16(map, 16, 0xffff);
        Put16(map, 20, character);
        Put16(map, 22, 0xffff);
        Put16(map, 24, indirect ? 1 : glyph - character);
        Put16(map, 26, 1);
        if (indirect)
        {
            Put16(map, 28, 4); // idRangeOffset is relative to its own address.
            Put16(map, 32, glyph - 1);
        }
        return map;
    }

    internal static byte[] Map12(params (uint First, uint Last, uint Glyph)[] groups)
    {
        byte[] map = new byte[16 + 12 * groups.Length];
        Put16(map, 0, 12);
        Put32(map, 4, (uint)map.Length);
        Put32(map, 12, (uint)groups.Length);
        for (int i = 0; i < groups.Length; i++)
        {
            int start = 16 + 12 * i;
            Put32(map, start, groups[i].First);
            Put32(map, start + 4, groups[i].Last);
            Put32(map, start + 8, groups[i].Glyph);
        }
        return map;
    }

    internal static ushort U16(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset));
    internal static uint U32(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));
    internal static void Put16(byte[] bytes, int offset, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset), unchecked((ushort)value));
    internal static void Put32(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
