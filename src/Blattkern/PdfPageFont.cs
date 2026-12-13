using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Blattkern;

// One resource per drawn handle within a single Finish snapshot. CIDs identify the original
// characters, so two characters can share an outline while retaining distinct Unicode mappings.
internal sealed class PdfPageFont(PdfFontHandle handle, int index, int firstFontNumber)
{
    private const int ObjectsPerFont = 6;
    private readonly Dictionary<char, ushort> codes = [];
    private readonly List<char> characters = [];

    internal PdfFontHandle Handle { get; } = handle;
    internal string ResourceName { get; } = FormattableString.Invariant($"F{index + 1}");
    internal int ObjectNumber { get; } = firstFontNumber + index * ObjectsPerFont;

    internal void AppendCodes(StringBuilder content, string text)
    {
        // DrawText validated the run. Every scalar in the supported repertoire fits one UTF-16 code unit.
        foreach (char character in text)
        {
            if (!codes.TryGetValue(character, out ushort code))
            {
                code = checked((ushort)(characters.Count + 1)); // CID 0 is .notdef.
                codes.Add(character, code);
                characters.Add(character);
            }
            content.Append(CultureInfo.InvariantCulture, $"{code:X4}");
        }
    }

    internal void WriteObjects(PdfPageWriter writer)
    {
        var font = Handle.Font;
        var descriptor = font.Descriptor;
        var (program, remap) = font.PageProgram(characters);
        var name = descriptor.PostScriptName;
        if (remap is not null) name = SubsetPrefix(program.Span, index) + name;
        int descendantNumber = ObjectNumber + 1;
        int descriptorNumber = ObjectNumber + 2;
        int programNumber = ObjectNumber + 3;
        int glyphMapNumber = ObjectNumber + 4;
        int unicodeNumber = ObjectNumber + 5;
        writer.WriteObject(FormattableString.Invariant(
            $"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{descendantNumber} 0 R] /ToUnicode {unicodeNumber} 0 R >>"));

        var glyphMap = new byte[2 * (characters.Count + 1)];
        var widths = new StringBuilder();
        for (int i = 0; i < characters.Count; i++)
        {
            ushort glyph = font.GlyphId(characters[i]);
            BinaryPrimitives.WriteUInt16BigEndian(glyphMap.AsSpan(2 * (i + 1)), remap is null ? glyph : remap[glyph]);
            widths.Append(CultureInfo.InvariantCulture, $" {Handle.Width(glyph):0.######}");
        }
        writer.WriteObject(FormattableString.Invariant(
            $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {descriptorNumber} 0 R /W [1 [{widths} ]] /CIDToGIDMap {glyphMapNumber} 0 R >>"));

        var description = new StringBuilder();
        description.Append(CultureInfo.InvariantCulture,
            $"<< /Type /FontDescriptor /FontName /{name} /Flags {descriptor.Flags} /FontBBox [{descriptor.XMin:0.######} {descriptor.YMin:0.######} {descriptor.XMax:0.######} {descriptor.YMax:0.######}]");
        description.Append(CultureInfo.InvariantCulture,
            $" /ItalicAngle {descriptor.ItalicAngle:0.######} /Ascent {descriptor.Ascent:0.######} /Descent {descriptor.Descent:0.######} /CapHeight {descriptor.CapHeight:0.######} /StemV {descriptor.StemV:0.######} /FontFile2 {programNumber} 0 R >>");
        writer.WriteObject(description.ToString());
        writer.WriteStream(program.Span, FormattableString.Invariant($" /Length1 {program.Length}"));
        writer.WriteStream(glyphMap);
        writer.WriteStream(EncodeToUnicode());
    }

    private static string SubsetPrefix(ReadOnlySpan<byte> program, int index)
    {
        // The first letter guarantees distinct tags for all eight possible handles.
        // The other five depend on the subset, independent of host and process.
        Span<char> prefix = stackalloc char[7];
        prefix[0] = (char)('A' + index);
        var hash = SHA256.HashData(program);
        for (int i = 0; i < 5; i++) prefix[i + 1] = (char)('A' + hash[i] % 26);
        prefix[6] = '+';
        return new string(prefix);
    }

    private byte[] EncodeToUnicode()
    {
        var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        map.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        map.Append(CultureInfo.InvariantCulture, $"/CMapName /{ResourceName}-UCS def\n/CMapType 2 def\n");
        map.Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        const int maxBlockSize = 100;
        for (int start = 0; start < characters.Count; start += maxBlockSize)
        {
            int end = Math.Min(start + maxBlockSize, characters.Count);
            map.Append(CultureInfo.InvariantCulture, $"{end - start} beginbfchar\n");
            for (int i = start; i < end; i++)
                map.Append(CultureInfo.InvariantCulture, $"<{i + 1:X4}> <{(int)characters[i]:X4}>\n");
            map.Append("endbfchar\n");
        }
        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.ASCII.GetBytes(map.ToString());
    }
}
