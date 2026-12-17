using System.Security.Cryptography;
using System.Text;

namespace Blattkern;

internal sealed record TrueTypeFontDescriptor(string PostScriptName, int Flags,
    decimal XMin, decimal YMin, decimal XMax, decimal YMax, decimal Ascent, decimal Descent,
    decimal CapHeight, decimal ItalicAngle, decimal StemV);

internal sealed partial class TrueTypeFont
{
    private static TrueTypeFontDescriptor ReadDescriptor(string name, ReadOnlySpan<byte> head,
        ReadOnlySpan<byte> hhea, ReadOnlySpan<byte> os2, ReadOnlySpan<byte> post,
        ReadOnlySpan<byte> capitalH, ReadOnlySpan<byte> verticalBar)
    {
        int unitsPerEm = U16(head, 18);
        decimal Scale(int units) => decimal.Round(1000m * units / unitsPerEm, 6, MidpointRounding.ToEven);

        int ascent = I16(hhea, 4);
        int capHeight = U16(os2, 0) >= 2 ? I16(os2, 88) : 0;
        if (capHeight == 0) capHeight = capitalH.IsEmpty ? ascent : I16(capitalH, 8);

        decimal italicAngle = unchecked((int)U32(post, 4)) / 65536m;
        int flags = 4; // Symbolic: the embedded CIDFont uses a custom character collection.
        if (U32(post, 12) != 0) flags |= 1; // FixedPitch
        if (os2[30] is >= 1 and <= 5 or 7) flags |= 2; // IBM serif family classes
        if (os2[30] == 10) flags |= 8; // Script
        if (italicAngle != 0 || (U16(os2, 62) & 1) != 0) flags |= 64; // Italic

        // TrueType has no stem-thickness metric. The upright bar gives a single stroke
        // without serifs. For a slanted or missing bar, estimate from the weight class.
        int weight = Math.Clamp((int)U16(os2, 4), 1, 1000);
        decimal stemV = 50 + weight * weight / 4225;
        if (italicAngle == 0 && !verticalBar.IsEmpty)
        {
            int width = I16(verticalBar, 6) - I16(verticalBar, 2);
            if (width > 0) stemV = Scale(width);
        }

        return new(name, flags, Scale(I16(head, 36)), Scale(I16(head, 38)),
            Scale(I16(head, 40)), Scale(I16(head, 42)), Scale(ascent), Scale(I16(hhea, 6)),
            Scale(capHeight), italicAngle, stemV);
    }

    // loca and every nonempty glyph header have already been validated.
    private static ReadOnlySpan<byte> GlyphHeader(ushort glyph, ReadOnlySpan<byte> loca, int entrySize, ReadOnlySpan<byte> glyf)
    {
        if (glyph == 0) return [];
        int index = glyph * entrySize;
        int start = entrySize == 2 ? 2 * U16(loca, index) : (int)U32(loca, index);
        int end = entrySize == 2 ? 2 * U16(loca, index + 2) : (int)U32(loca, index + 4);
        return start == end ? [] : glyf.Slice(start, 10);
    }

    // The page writer uses the escaped spelling. Incremental revisions serialize PdfName values themselves.
    internal string UnescapedPostScriptName => Descriptor.PostScriptName.Replace("#23", "#", StringComparison.Ordinal);

    // Windows encodings 3–5 store names in code pages whose printable ASCII
    // subset is unchanged. The other defined Windows encodings use UTF-16BE.
    private static int NameCharacterSize(int platform, int encoding) => (platform, encoding) switch
    {
        (0, _) or (3, 0 or 1 or 2 or 6 or 10) => 2,
        (1, 0) or (3, 3 or 4 or 5) => 1,
        _ => 0
    };

    // Name ID 6 uses printable PostScript name characters on all platforms. Return
    // the PDF name spelling, escaping the one extra delimiter used by PDF (#).
    private static string ReadPostScriptName(ReadOnlySpan<byte> name, ReadOnlySpan<byte> program)
    {
        int count = U16(name, 2), storage = U16(name, 4);
        for (int i = 0; i < count; i++)
        {
            var record = name.Slice(6 + i * 12, 12);
            if (U16(record, 6) != 6) continue;
            int offset = storage + U16(record, 10), length = U16(record, 8);
            if (offset > name.Length - length) throw Bad("Invalid name string offset or length.");

            int characterSize = NameCharacterSize(U16(record, 0), U16(record, 2));
            if (characterSize == 0) continue;
            if (length == 0 || length > 63 * characterSize || length % characterSize != 0) continue;
            var data = name.Slice(offset, length);
            string candidate = (characterSize == 2 ? Encoding.BigEndianUnicode : Encoding.Latin1).GetString(data);
            if (candidate.Any(c => c is < '!' or > '~' or '[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%'))
                continue;
            return candidate.Replace("#", "#23", StringComparison.Ordinal);
        }

        // A usable Unicode cmap and TrueType outlines can exist without a PostScript name.
        return "Blattkern-" + Convert.ToHexString(SHA256.HashData(program).AsSpan(0, 12));
    }
}
