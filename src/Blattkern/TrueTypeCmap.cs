using System.Buffers.Binary;

namespace Blattkern;

// Holds a view of one Unicode subtable in the document's owned font bytes.
internal sealed class TrueTypeCmap
{
    private readonly ReadOnlyMemory<byte> data;
    private readonly int count;
    private readonly int format;

    private TrueTypeCmap(ReadOnlyMemory<byte> data, int count, int format)
    {
        this.data = data;
        this.count = count;
        this.format = format;
    }

    internal static TrueTypeCmap Parse(ReadOnlyMemory<byte> table, int glyphCount, bool simpleFont)
    {
        var bytes = table.Span;
        if (bytes.Length < 4 || U16(bytes, 0) != 0)
            throw Invalid("invalid header or version");
        int records = U16(bytes, 2);
        int directoryEnd = 4 + 8 * records;
        if (records == 0 || directoryEnd > bytes.Length)
            throw Invalid("invalid encoding record count");

        int bestRank = int.MaxValue;
        int selected = 0;
        for (int i = 4; i < directoryEnd; i += 8)
        {
            uint offset = U32(bytes, i + 4);
            if (offset < directoryEnd || offset > bytes.Length - 2)
                throw Invalid("encoding record points outside the subtable area");
            int rank = (U16(bytes, i), U16(bytes, i + 2), U16(bytes, (int)offset)) switch
            {
                (3, 10, 12) => 0,
                (0, 4, 12) => 1,
                (3, 1, 4) => 2,
                (0, 3, 4) => 3,
                _ => int.MaxValue
            };
            // A nonsymbolic simple font uses the Windows Unicode BMP cmap for named characters.
            if (simpleFont && rank != 2) continue;
            if (simpleFont && bestRank == 2 && offset != selected)
                throw Invalid("ambiguous Windows Unicode BMP subtables");
            if (rank < bestRank)
            {
                selected = (int)offset;
                bestRank = rank;
            }
        }
        if (bestRank == int.MaxValue)
            throw new PdfException(PdfErrorCode.UnsupportedFeature, "The font has no supported Unicode cmap.");
        var subtable = table[selected..];
        return bestRank < 2 ? ParseFormat12(subtable, glyphCount) : ParseFormat4(subtable, glyphCount);
    }

    private static TrueTypeCmap ParseFormat12(ReadOnlyMemory<byte> subtable, int glyphCount)
    {
        var bytes = subtable.Span;
        if (bytes.Length < 16 || U16(bytes, 2) != 0 || U32(bytes, 8) != 0)
            throw Invalid("invalid format 12 header");
        uint length = U32(bytes, 4);
        uint groups = U32(bytes, 12);
        if (length > bytes.Length || 16UL + 12UL * groups != length)
            throw Invalid("invalid format 12 group count or length");

        int previousEnd = -1;
        for (int i = 16; i < (int)length; i += 12)
        {
            uint start = U32(bytes, i);
            uint end = U32(bytes, i + 4);
            uint firstGlyph = U32(bytes, i + 8);
            if (start <= previousEnd || start > end || end > 0x10ffff)
                throw Invalid("unordered or invalid format 12 character range");
            if ((ulong)firstGlyph + (end - start) >= (uint)glyphCount)
                throw Invalid("format 12 group references a nonexistent glyph");
            previousEnd = (int)end;
        }
        return new TrueTypeCmap(subtable[..(int)length], (int)groups, 12);
    }

    private static TrueTypeCmap ParseFormat4(ReadOnlyMemory<byte> subtable, int glyphCount)
    {
        var bytes = subtable.Span;
        if (bytes.Length < 16 || U16(bytes, 4) != 0)
            throw Invalid("invalid format 4 header");
        int length = U16(bytes, 2);
        int segmentCountX2 = U16(bytes, 6);
        int count = segmentCountX2 / 2;
        int glyphArray = 16 + 8 * count;
        if (count == 0 || (segmentCountX2 & 1) != 0 || (length & 1) != 0 ||
            length > bytes.Length || glyphArray > length)
            throw Invalid("invalid format 4 segment count or length");
        var map = new TrueTypeCmap(subtable[..length], count, 4);
        if (U16(bytes, 14 + 2 * count) != 0 || U16(bytes, 14 + 2 * (count - 1)) != 0xffff ||
            map.ReadSegment4(count - 1).Start != 0xffff)
            throw Invalid("invalid format 4 padding or final segment");

        int previousEnd = -1;
        for (int i = 0; i < count; i++)
        {
            int end = U16(bytes, 14 + 2 * i);
            var segment = map.ReadSegment4(i);
            if (segment.Start <= previousEnd || segment.Start > end)
                throw Invalid("unordered or invalid format 4 character range");
            if (segment.GlyphArrayOffset != 0 &&
                ((segment.GlyphArrayOffset & 1) != 0 || segment.GlyphArrayOffset < glyphArray ||
                 segment.GlyphArrayOffset + 2 * (end - segment.Start) > length - 2))
                throw Invalid("format 4 glyph array offset is out of bounds");
            // Ordered, disjoint segments bound the entire validation pass to 65,536 lookups.
            for (int code = segment.Start; code <= end; code++)
                if (segment.GlyphId(bytes, code) >= glyphCount)
                    throw Invalid("format 4 segment references a nonexistent glyph");
            previousEnd = end;
        }
        return map;
    }

    internal ushort GlyphId(int scalar)
    {
        var bytes = data.Span;
        int lo = 0, hi = count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            uint end = format == 12 ? U32(bytes, 20 + 12 * mid) : U16(bytes, 14 + 2 * mid);
            if (end < scalar) lo = mid + 1;
            else hi = mid;
        }
        if (lo == count) return 0;
        if (format == 12)
        {
            int group = 16 + 12 * lo;
            int start = (int)U32(bytes, group);
            return scalar < start ? (ushort)0 : (ushort)(U32(bytes, group + 8) + (scalar - start));
        }
        var segment = ReadSegment4(lo);
        return scalar < segment.Start ? (ushort)0 : segment.GlyphId(bytes, scalar);
    }

    private Segment4 ReadSegment4(int index)
    {
        var bytes = data.Span;
        int startWord = 16 + 2 * count + 2 * index;
        int rangeWord = startWord + 4 * count;
        int offset = U16(bytes, rangeWord);
        return new(U16(bytes, startWord), U16(bytes, startWord + 2 * count), offset == 0 ? 0 : rangeWord + offset);
    }

    private readonly record struct Segment4(int Start, int Delta, int GlyphArrayOffset)
    {
        internal ushort GlyphId(ReadOnlySpan<byte> bytes, int code)
        {
            if (GlyphArrayOffset == 0) return unchecked((ushort)(code + Delta));
            int glyph = U16(bytes, GlyphArrayOffset + 2 * (code - Start));
            return glyph == 0 ? (ushort)0 : unchecked((ushort)(glyph + Delta));
        }
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
    private static ArgumentException Invalid(string reason) => new($"Invalid TrueType cmap: {reason}.", "fontBytes");
}
