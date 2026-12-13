using System.Buffers.Binary;
using System.Text;

namespace Blattkern;

internal sealed partial class TrueTypeFont
{
    // Called only for a used page font, after all pages of this snapshot have assigned CIDs.
    internal (ReadOnlyMemory<byte> Program, ushort[]? Remap) PageProgram(List<char> characters)
    {
        var permissions = Table("OS/2").Span;
        if (U16(permissions, 0) >= 2 && (U16(permissions, 8) & 0x0100) != 0)
            return (Program, null);

        var sorted = characters.ToArray();
        Array.Sort(sorted);
        byte[] head = Table("head").ToArray(), hhea = Table("hhea").ToArray(), maxp = Table("maxp").ToArray();
        var remap = new ushort[U16(maxp, 4)];
        byte[] os2 = permissions.ToArray();
        var (glyf, loca, hmtx) = SubsetOutlines(sorted, remap, hhea, os2);
        int count = hmtx.Length / 4;
        // Preserve the face-wide head bounds and PDF FontBBox. Tightening the
        // bounds changes subpixel positioning in Poppler at some text sizes.
        Put16(head, 50, 1); // Long loca offsets.
        Put32(head, 8, 0); // Filled after computing the table checksums.
        Put16(hhea, 34, count);
        Put16(maxp, 4, count);
        Put16(os2, 64, sorted[0]);
        Put16(os2, 66, sorted[^1]);
        byte[] post = Table("post")[..32].ToArray();
        Put32(post, 0, 0x00030000); // Format 3 has no glyph-name indices.

        // Retain global hinting data. Layout, bitmap and other glyph-indexed tables
        // refer to the old numbering and are not used to paint positioned outlines.
        var subset = new SortedDictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["OS/2"] = os2, ["cmap"] = SubsetCmap(sorted, remap),
            ["glyf"] = glyf,
            ["head"] = head, ["hhea"] = hhea, ["hmtx"] = hmtx, ["loca"] = loca,
            ["maxp"] = maxp, ["name"] = Table("name"), ["post"] = post
        };
        foreach (string tag in new[] { "cvt ", "fpgm", "gasp", "prep" })
            if (tables.TryGetValue(tag, out var range) && range.Length > 0) subset.Add(tag, Table(tag));
        return (WriteSfnt(subset), remap);
    }

    private ReadOnlyMemory<byte> Table(string tag)
    {
        var range = tables[tag];
        return Program.Slice(range.Offset, range.Length);
    }

    private (ReadOnlyMemory<byte> Glyf, byte[] Loca, byte[] Hmtx) SubsetOutlines(
        char[] sorted, ushort[] remap, Span<byte> hhea, Span<byte> os2)
    {
        Array.Fill(remap, ushort.MaxValue);
        var glyphs = new List<ushort>();
        void Include(ushort glyph)
        {
            if (remap[glyph] != ushort.MaxValue) return;
            remap[glyph] = (ushort)glyphs.Count;
            glyphs.Add(glyph);
        }

        Include(0); // Keep .notdef at GID 0, including its own components.
        foreach (char character in sorted) Include(GlyphId(character));

        var locations = Table("loca");
        var outlines = Table("glyf");
        bool shortOffsets = I16(Table("head").Span, 50) == 0;
        int Offset(int glyph) => shortOffsets ? 2 * U16(locations.Span, 2 * glyph) : (int)U32(locations.Span, 4 * glyph);

        // Visit each validated glyph once, even for nested composites with shared children.
        // Copy the original instructions, transforms and point attachments verbatim.
        using var glyf = new MemoryStream();
        var offsets = new List<int>();
        for (int i = 0; i < glyphs.Count; i++)
        {
            int original = glyphs[i], start = Offset(original), end = Offset(original + 1);
            offsets.Add((int)glyf.Length);
            if (start == end) continue;
            glyf.Write(outlines.Span[start..end]);
            if ((glyf.Length & 1) != 0) glyf.WriteByte(0);
            var copy = glyf.GetBuffer().AsSpan(offsets[i], end - start);
            if (I16(copy, 0) >= 0) continue;
            int position = 10, flags;
            do
            {
                flags = U16(copy, position);
                ushort child = U16(copy, position + 2);
                Include(child);
                Put16(copy, position + 2, remap[child]);
                position += ComponentSize(flags);
            }
            while ((flags & 0x20) != 0);
        }

        int count = glyphs.Count;
        byte[] loca = new byte[4 * (count + 1)], hmtx = new byte[4 * count];
        var metrics = Table("hmtx").Span;
        int longCount = longMetrics.Length / 4;
        var horizontal = new HorizontalMetrics();
        for (int i = 0; i < count; i++)
        {
            ushort glyph = glyphs[i];
            Put32(loca, 4 * i, (uint)offsets[i]);
            int bearing = glyph < longCount ? 4 * glyph + 2 : 4 * longCount + 2 * (glyph - longCount);
            int advance = AdvanceWidth(glyph), left = I16(metrics, bearing);
            Put16(hmtx, 4 * i, advance);
            PutSigned16(hmtx, 4 * i + 2, left);
            horizontal.Include(advance, left, outlines.Span[Offset(glyph)..Offset(glyph + 1)]);
        }
        horizontal.Write(hhea, os2);
        Put32(loca, 4 * count, (uint)glyf.Length);
        // A blank .notdef and only spaces leave all offsets at zero. Keep a byte
        // outside every glyph so font sanitizers see a nonempty required table.
        if (glyf.Length == 0) glyf.WriteByte(0);
        return (glyf.GetBuffer().AsMemory(0, (int)glyf.Length), loca, hmtx);
    }

    private struct HorizontalMetrics
    {
        private int maxAdvance, nonzero, minLeft, minRight, maxExtent;
        private long total;
        private bool hasInk;

        internal void Include(int advance, int left, ReadOnlySpan<byte> glyph)
        {
            maxAdvance = Math.Max(maxAdvance, advance);
            total += advance;
            if (advance != 0) nonzero++;

            // Glyphs without contours still have advances, but no ink extents.
            if (glyph.IsEmpty || I16(glyph, 0) == 0) return;
            int extent = left + I16(glyph, 6) - I16(glyph, 2);
            minLeft = hasInk ? Math.Min(minLeft, left) : left;
            minRight = hasInk ? Math.Min(minRight, advance - extent) : advance - extent;
            maxExtent = hasInk ? Math.Max(maxExtent, extent) : extent;
            hasInk = true;
        }

        internal readonly void Write(Span<byte> hhea, Span<byte> os2)
        {
            Put16(hhea, 10, maxAdvance);
            PutSigned16(hhea, 12, minLeft);
            PutSigned16(hhea, 14, minRight);
            PutSigned16(hhea, 16, maxExtent);
            // OS/2 version 3 replaced the legacy weighted Latin average.
            if (U16(os2, 0) >= 3)
                PutSigned16(os2, 2, nonzero == 0 ? 0 : (int)((total + nonzero / 2) / nonzero));
        }
    }

    private byte[] SubsetCmap(char[] sorted, ushort[] remap)
    {
        // Windows Unicode BMP format 4. One segment per drawn scalar keeps aliases
        // distinct, followed by the required U+FFFF sentinel mapping to glyph zero.
        int segments = sorted.Length + 1;
        byte[] result = new byte[12 + 16 + 8 * segments];
        Put16(result, 2, 1);
        Put16(result, 4, 3);
        Put16(result, 6, 1);
        Put32(result, 8, 12);
        var map = result.AsSpan(12);
        Put16(map, 0, 4);
        Put16(map, 2, map.Length);
        Put16(map, 6, 2 * segments);
        WriteSearchFields(map[8..], segments, 2);
        for (int i = 0; i < segments; i++)
        {
            int scalar = i == sorted.Length ? 0xffff : sorted[i];
            int glyph = i == sorted.Length ? 0 : remap[GlyphId(scalar)];
            Put16(map, 14 + 2 * i, scalar);
            Put16(map, 16 + 2 * segments + 2 * i, scalar);
            Put16(map, 16 + 4 * segments + 2 * i, unchecked((ushort)(glyph - scalar)));
        }
        return result;
    }

    private static byte[] WriteSfnt(SortedDictionary<string, ReadOnlyMemory<byte>> subset)
    {
        static int Padded(int length) => (length + 3) & ~3;
        int offset = 12 + 16 * subset.Count;
        byte[] program = new byte[offset + subset.Values.Sum(table => Padded(table.Length))];
        Put32(program, 0, 0x00010000);
        Put16(program, 4, subset.Count);
        WriteSearchFields(program.AsSpan(6), subset.Count, 16);
        int entry = 12, head = 0;
        foreach (var (tag, table) in subset)
        {
            if (tag == "head") head = offset;
            var padded = program.AsSpan(offset, Padded(table.Length));
            table.Span.CopyTo(padded);
            Encoding.ASCII.GetBytes(tag, program.AsSpan(entry, 4));
            Put32(program, entry + 4, Checksum(padded));
            Put32(program, entry + 8, (uint)offset);
            Put32(program, entry + 12, (uint)table.Length);
            offset += padded.Length;
            entry += 16;
        }
        Put32(program, head + 8, unchecked(0xb1b0afbau - Checksum(program)));
        return program;
    }

    private static void WriteSearchFields(Span<byte> fields, int count, int size)
    {
        int power = int.Log2(count);
        int range = size << power;
        Put16(fields, 0, range);
        Put16(fields, 2, power);
        Put16(fields, 4, count * size - range);
    }

    private static uint Checksum(ReadOnlySpan<byte> padded)
    {
        uint sum = 0;
        for (int i = 0; i < padded.Length; i += 4) sum = unchecked(sum + U32(padded, i));
        return sum;
    }

    private static void Put16(Span<byte> data, int offset, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(data[offset..], checked((ushort)value));

    private static void PutSigned16(Span<byte> data, int offset, int value) =>
        BinaryPrimitives.WriteInt16BigEndian(data[offset..], short.CreateSaturating(value));

    private static void Put32(Span<byte> data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data[offset..], value);
}
