using System.Buffers.Binary;
using System.Text;

namespace Blattkern;

internal sealed partial class TrueTypeFont
{
    private readonly TrueTypeCmap cmap;
    private readonly ReadOnlyMemory<byte> longMetrics;
    private readonly Dictionary<string, TableRange> tables;

    private TrueTypeFont(ReadOnlyMemory<byte> program, Dictionary<string, TableRange> tables,
        TrueTypeCmap cmap, ReadOnlyMemory<byte> longMetrics,
        int unitsPerEm, int ascent, int descent, TrueTypeFontDescriptor descriptor)
    {
        Program = program;
        this.tables = tables;
        this.cmap = cmap;
        this.longMetrics = longMetrics;
        UnitsPerEm = unitsPerEm;
        Ascent = ascent;
        Descent = descent;
        Descriptor = descriptor;
    }

    internal ReadOnlyMemory<byte> Program { get; }
    internal int UnitsPerEm { get; }
    internal int Ascent { get; }
    internal int Descent { get; }
    internal TrueTypeFontDescriptor Descriptor { get; }
    internal ushort GlyphId(int scalar) => cmap.GlyphId(scalar);

    // Glyphs beyond the last long metric have their own side bearings but share its advance.
    internal int AdvanceWidth(ushort glyph) => U16(longMetrics.Span, Math.Min(glyph * 4, longMetrics.Length - 4));

    internal static TrueTypeFont Parse(ReadOnlySpan<byte> fontBytes) => ParseForEmbedding(fontBytes, simpleFont: false)
        ?? throw Unsupported("OS/2.fsType prohibits full outline embedding.");

    internal static TrueTypeFont? ParseForEmbedding(ReadOnlySpan<byte> fontBytes, bool simpleFont)
    {
        // RegisterFont checks document byte limits before entry. Parse the private snapshot so
        // every validated offset refers to the same bytes retained for eventual embedding.
        ReadOnlyMemory<byte> program = fontBytes.ToArray();
        var tables = ReadDirectory(program.Span);
        if (tables.ContainsKey("fvar") || tables.ContainsKey("gvar"))
            throw Unsupported("Variable fonts are unsupported.");
        if (tables.ContainsKey("CFF ") || tables.ContainsKey("CFF2"))
            throw Unsupported("CFF outlines are unsupported.");
        bool hasBitmaps = tables.ContainsKey("CBDT") || tables.ContainsKey("EBDT") || tables.ContainsKey("sbix");
        if (hasBitmaps && !tables.ContainsKey("glyf"))
            throw Unsupported("Bitmap-only fonts are unsupported.");

        ReadOnlyMemory<byte> Table(string tag, int minimum)
        {
            if (!tables.TryGetValue(tag, out var table)) throw Bad($"Missing {tag} table.");
            if (table.Length < minimum) throw Bad($"Truncated {tag} table.");
            return program.Slice(table.Offset, table.Length);
        }

        var os2 = Table("OS/2", 10).Span;
        if (!AllowsEmbedding(os2)) return null;
        var name = Table("name", 6).Span;
        CheckNameHeader(name);
        var head = Table("head", 54).Span;
        if (U32(head, 0) != 0x00010000 || U32(head, 12) != 0x5F0F3CF5 || I16(head, 52) != 0)
            throw Bad("Invalid head table header.");
        int unitsPerEm = U16(head, 18);
        if (unitsPerEm is < 16 or > 16384) throw Bad("Invalid head.unitsPerEm.");

        var maxp = Table("maxp", 32).Span;
        int glyphCount = U16(maxp, 4);
        if (U32(maxp, 0) != 0x00010000 || glyphCount == 0) throw Bad("Invalid TrueType maxp table.");
        var post = Table("post", 32).Span;
        CheckPostHeader(post, glyphCount);
        var hhea = Table("hhea", 36).Span;
        if (U32(hhea, 0) != 0x00010000 || I16(hhea, 32) != 0) throw Bad("Invalid hhea table header.");
        int metricCount = U16(hhea, 34);
        if (metricCount == 0 || metricCount > glyphCount) throw Bad("Invalid hhea.numberOfHMetrics.");
        var hmtx = Table("hmtx", 4 * metricCount + 2 * (glyphCount - metricCount));

        int locationFormat = I16(head, 50);
        if (locationFormat is not (0 or 1)) throw Bad("Invalid head.indexToLocFormat.");
        int entrySize = locationFormat == 0 ? 2 : 4;
        var loca = Table("loca", (glyphCount + 1) * entrySize);
        var glyf = Table("glyf", 0).Span;
        bool hasOutlinePoints = ValidateOutlines(loca.Span, entrySize, glyf, glyphCount);
        if (hasBitmaps && !hasOutlinePoints) throw Unsupported("Bitmap-only fonts are unsupported.");
        var cmap = TrueTypeCmap.Parse(Table("cmap", 4), glyphCount, simpleFont);
        var descriptor = ReadDescriptor(ReadPostScriptName(name, program.Span), head, hhea, os2, post,
            GlyphHeader(cmap.GlyphId('H'), loca.Span, entrySize, glyf),
            GlyphHeader(cmap.GlyphId('|'), loca.Span, entrySize, glyf));
        return new(program, tables, cmap, hmtx[..(metricCount * 4)], unitsPerEm, I16(hhea, 4), I16(hhea, 6), descriptor);
    }

    private readonly record struct TableRange(int Offset, int Length);

    private static Dictionary<string, TableRange> ReadDirectory(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) throw Bad("Truncated sfnt signature.");
        var signature = data[..4];
        if (signature.SequenceEqual("OTTO"u8) || signature.SequenceEqual("ttcf"u8) ||
            signature.SequenceEqual("wOFF"u8) || signature.SequenceEqual("wOF2"u8) || signature.SequenceEqual("typ1"u8))
            throw Unsupported($"Unsupported font format {Encoding.Latin1.GetString(signature)}.");
        if (U32(data, 0) != 0x00010000 && !signature.SequenceEqual("true"u8)) throw Bad("Invalid sfnt signature.");
        if (data.Length < 12) throw Bad("Truncated sfnt table directory.");
        int count = U16(data, 4);
        int directoryEnd = 12 + count * 16;
        if (count == 0 || directoryEnd > data.Length) throw Bad("Invalid sfnt table directory size.");

        var tables = new Dictionary<string, TableRange>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; ++i)
        {
            var record = data.Slice(12 + i * 16, 16);
            string tag = Encoding.Latin1.GetString(record[..4]);
            uint offset = U32(record, 8), length = U32(record, 12);
            if (offset < directoryEnd || (offset & 3) != 0 || offset > data.Length || length > data.Length - offset)
                throw Bad($"Invalid sfnt offset or length for {tag}.");
            if (!tables.TryAdd(tag, new((int)offset, (int)length))) throw Bad($"Duplicate sfnt table {tag}.");
        }

        int previousEnd = directoryEnd;
        foreach (var range in tables.Values.OrderBy(table => table.Offset))
        {
            if (range.Length == 0) continue;
            if (range.Offset < previousEnd) throw Bad("Overlapping sfnt tables.");
            previousEnd = range.Offset + range.Length;
        }
        return tables;
    }

    private static void CheckNameHeader(ReadOnlySpan<byte> name)
    {
        int version = U16(name, 0);
        if (version > 1) throw Bad("Invalid name table version.");
        int recordsEnd = 6 + 12 * U16(name, 2);
        if (version == 1)
        {
            if (recordsEnd > name.Length - 2) throw Bad("Truncated name language-tag directory.");
            recordsEnd += 2 + 4 * U16(name, recordsEnd);
        }
        int storageOffset = U16(name, 4);
        if (storageOffset < recordsEnd || storageOffset > name.Length) throw Bad("Invalid name string storage offset.");
    }

    private static void CheckPostHeader(ReadOnlySpan<byte> post, int glyphCount)
    {
        uint version = U32(post, 0);
        if (version is 0x00010000 or 0x00030000) return;
        if (version == 0x00040000) // Apple's format 4 stores one character code per glyph after the header.
        {
            if (post.Length < 32 + 2 * glyphCount) throw Bad("Truncated post character codes.");
            return;
        }
        int indexSize = version switch { 0x00020000 => 2, 0x00025000 or 0x00028000 => 1,
            _ => throw Bad("Invalid post table version.") };
        if (post.Length < 34 + indexSize * glyphCount || U16(post, 32) != glyphCount)
            throw Bad("Invalid post glyph name directory.");
    }

    private static bool AllowsEmbedding(ReadOnlySpan<byte> os2)
    {
        int version = U16(os2, 0);
        // Legacy version 0 may end at usLastCharIndex. Later versions have fixed minimum lengths.
        int minimum = version switch { 0 => 68, 1 => 86, 2 or 3 or 4 => 96, 5 => 100,
            _ => throw Unsupported($"Unsupported OS/2 version {version}.") };
        if (os2.Length < minimum) throw Bad("Truncated OS/2 table.");
        int flags = U16(os2, 8);
        // Bit zero has never represented an embedding permission. Versions 0 and 1
        // require readers to ignore the upper twelve bits, including the later bitmap flag.
        int reserved = version < 2 ? 0x0001 : 0xFCF1;
        if ((flags & reserved) != 0) throw Bad("Invalid reserved bits in OS/2.fsType.");
        int permissions = flags & 0x000E;
        if (version >= 3 && (permissions & (permissions - 1)) != 0)
            throw Bad("Conflicting OS/2.fsType permissions.");
        // Versions 0–2 permit the least restrictive of multiple grants. Bits above the
        // permission field became meaningful in version 2. Full embedding permits no-subsetting.
        return permissions != 0x0002 && (version < 2 || (flags & 0x0200) == 0);
    }

    private readonly record struct Component(ushort Glyph, ushort ChildPoint, int ParentPoint);

    private static bool ValidateOutlines(ReadOnlySpan<byte> loca, int entrySize, ReadOnlySpan<byte> glyf, int glyphCount)
    {
        // Store component references and point counts without expanding outlines.
        var componentStarts = new int[glyphCount + 1];
        var components = new List<Component>();
        var incoming = new int[glyphCount];
        var pointCounts = new int[glyphCount];
        bool hasOutline = false;
        if ((entrySize == 2 ? U16(loca, 0) : U32(loca, 0)) != 0) throw Bad("Invalid first loca offset.");
        int start = 0;
        for (int i = 0; i < glyphCount; ++i)
        {
            int position = (i + 1) * entrySize;
            uint end = entrySize == 2 ? (uint)U16(loca, position) * 2 : U32(loca, position);
            if (end < start || end > glyf.Length) throw Bad("Invalid loca offset into glyf.");
            var glyph = glyf[start..(int)end];
            if (!glyph.IsEmpty)
            {
                if (glyph.Length < 10) throw Bad("Truncated glyf header.");
                int contours = I16(glyph, 0);
                if (contours >= 0)
                {
                    pointCounts[i] = CheckSimpleGlyph(glyph, contours);
                    hasOutline |= pointCounts[i] > 0;
                }
                else CheckCompositeGlyph(glyph, components, incoming);
            }
            start = (int)end;
            componentStarts[i + 1] = components.Count;
        }
        if (components.Count > 0) CheckComponentPoints(componentStarts, components, incoming, pointCounts);
        return hasOutline;
    }

    private static int CheckSimpleGlyph(ReadOnlySpan<byte> glyph, int contours)
    {
        if (contours == 0 && glyph.Length == 10) return 0;
        int position = 10 + 2 * contours;
        if (position + 2 > glyph.Length) throw Bad("Truncated glyf contour endpoints.");
        int lastPoint = -1;
        for (int i = 0; i < contours; ++i)
        {
            int point = U16(glyph, 10 + 2 * i);
            if (point <= lastPoint) throw Bad("Invalid glyf contour endpoints.");
            lastPoint = point;
        }

        position += 2 + U16(glyph, position);
        if (position > glyph.Length) throw Bad("Truncated glyf instructions.");
        int coordinateBytes = 0;
        for (int remaining = lastPoint + 1; remaining > 0;)
        {
            if (position == glyph.Length) throw Bad("Truncated glyf point flags.");
            int flags = glyph[position++];
            int points = 1;
            if ((flags & 8) != 0)
            {
                if (position == glyph.Length) throw Bad("Truncated glyf repeat flag.");
                points += glyph[position++];
            }
            if (points > remaining) throw Bad("Invalid glyf point count.");
            int xSize = (flags & 2) != 0 ? 1 : (flags & 16) != 0 ? 0 : 2;
            int ySize = (flags & 4) != 0 ? 1 : (flags & 32) != 0 ? 0 : 2;
            coordinateBytes += points * (xSize + ySize);
            remaining -= points;
        }
        if (coordinateBytes > glyph.Length - position) throw Bad("Truncated glyf point coordinates.");
        return lastPoint + 1;
    }

    private static void CheckCompositeGlyph(ReadOnlySpan<byte> glyph, List<Component> components, int[] incoming)
    {
        int position = 10, flags;
        bool hasInstructions = false;
        do
        {
            if (glyph.Length - position < 4) throw Bad("Truncated composite glyf record.");
            flags = U16(glyph, position);
            ushort component = U16(glyph, position + 2);
            if (component >= incoming.Length) throw Bad("Invalid composite glyf reference.");
            int arguments = position + 4;
            bool words = (flags & 1) != 0;
            position += ComponentSize(flags);
            if (position > glyph.Length) throw Bad("Truncated composite glyf arguments or transform.");
            int parentPoint = -1;
            ushort childPoint = 0;
            if ((flags & 2) == 0)
            {
                parentPoint = words ? U16(glyph, arguments) : glyph[arguments];
                childPoint = words ? U16(glyph, arguments + 2) : glyph[arguments + 1];
            }
            components.Add(new(component, childPoint, parentPoint));
            incoming[component]++;
            hasInstructions |= (flags & 0x0100) != 0;
        }
        while ((flags & 0x20) != 0);
        if (hasInstructions && (glyph.Length - position < 2 || U16(glyph, position) > glyph.Length - position - 2))
            throw Bad("Truncated composite glyf instructions.");
    }

    private static int ComponentSize(int flags)
    {
        int transformSize = (flags & 0xC8) switch { 0 => 0, 0x08 => 2, 0x40 => 4, 0x80 => 8,
            _ => throw Bad("Invalid composite glyf transform.") };
        return 4 + ((flags & 1) != 0 ? 4 : 2) + transformSize;
    }

    private static void CheckComponentPoints(int[] starts, List<Component> components, int[] incoming, int[] pointCounts)
    {
        // Parents precede all their children in this order, including forward references.
        var order = new int[incoming.Length];
        int count = 0;
        for (int i = 0; i < incoming.Length; ++i)
            if (incoming[i] == 0) order[count++] = i;

        for (int cursor = 0; cursor < count; ++cursor)
        {
            int glyph = order[cursor];
            for (int i = starts[glyph]; i < starts[glyph + 1]; ++i)
            {
                ushort child = components[i].Glyph;
                if (--incoming[child] == 0) order[count++] = child;
            }
        }
        if (count != incoming.Length) throw Bad("Cyclic composite glyf references.");

        for (int cursor = count - 1; cursor >= 0; --cursor)
        {
            int glyph = order[cursor];
            for (int i = starts[glyph]; i < starts[glyph + 1]; ++i)
            {
                var component = components[i];
                int parentPoints = pointCounts[glyph], childPoints = pointCounts[component.Glyph];
                // Four phantom points follow each outline. They can anchor an attachment,
                // but only contour points contribute to the assembled parent's point count.
                if (component.ParentPoint >= 0 && (i == starts[glyph] ||
                    component.ParentPoint >= parentPoints + 4 || component.ChildPoint >= childPoints + 4))
                    throw Bad("Invalid composite glyf point attachment.");

                // Attachments have at most 16-bit indices. Saturate to avoid overflow in nested composites.
                pointCounts[glyph] = Math.Min(ushort.MaxValue + 1, parentPoints + childPoints);
            }
        }
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    private static short I16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16BigEndian(data[offset..]);
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
    private static ArgumentException Bad(string message) => new(message, "fontBytes");
    private static PdfException Unsupported(string message) => new(PdfErrorCode.UnsupportedFeature, message);
}
