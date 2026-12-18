using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Blattkern;

// Identity-H maps the two-byte character code directly to the CID used by /W. A simple font
// uses one byte, its encoding (including Differences), and /FirstChar + /Widths. ToUnicode
// overrides the character mapping in both cases. Avoid expanding a CID width range per glyph.
internal sealed class PdfGlyphFont
{
    // A present null is an invalid destination. It still overrides the font encoding.
    private readonly Dictionary<int, string?> unicode = [];
    private readonly List<WidthRange> widths = [];
    private readonly bool composite;
    private readonly double defaultWidth;
    private readonly string? simpleEncoding;
    private readonly string? standardFont;
    private readonly Dictionary<int, string?> differences = [];
    private readonly record struct WidthRange(int First, int Last, double Width, double[]? Widths = null);
    internal readonly record struct Glyph(string Text, double Width, bool WordSpace, bool HasUnicodeMapping);

    internal PdfGlyphFont(PdfInspectionObjects objects, PdfSyntax syntax, PdfDictionary font, ref int remainingFontMappings,
        bool allowInvalidToUnicodeText = false)
    {
        composite = objects.Name(font, "Subtype") == "Type0";
        if (composite)
        {
            if (objects.Name(font, "Encoding") != "Identity-H")
                throw Unsupported("Only the Identity-H composite font encoding is supported.");
            if (objects.Get<PdfArray>(font, "DescendantFonts") is not { Items.Count: 1 } children ||
                objects.Dictionary(children.Items[0]) is not { } cid) throw Bad("Missing descendant font.");
            defaultWidth = NumberOr(objects.Resolve(cid.Entries.GetValueOrDefault("DW")), 1000);
            if (objects.Get<PdfArray>(cid, "W") is { } w) ReadCidWidths(w.Items, objects);
        }
        else
        {
            var encoding = objects.Resolve(font.Entries.GetValueOrDefault("Encoding"));
            simpleEncoding = encoding is PdfName n ? n.Value : objects.Name(encoding as PdfDictionary, "BaseEncoding");
            if (objects.Get<PdfArray>(encoding as PdfDictionary, "Differences") is { } diff) ReadDifferences(diff);
            var descriptor = objects.Get<PdfDictionary>(font, "FontDescriptor");
            defaultWidth = NumberOr(objects.Resolve(descriptor?.Entries.GetValueOrDefault("MissingWidth")), 0);
            if (objects.Get<PdfArray>(font, "Widths") is { Items.Count: > 0 } w)
                AddWidths(Code(objects.Resolve(font.Entries.GetValueOrDefault("FirstChar")) ?? new PdfInteger(0)), w.Items, objects);
            else standardFont = objects.Name(font, "BaseFont");
        }
        widths.Sort((a, b) => a.First.CompareTo(b.First));
        for (int i = 1; i < widths.Count; ++i)
            if (widths[i].First <= widths[i - 1].Last) throw Bad("Overlapping font width ranges.");
        if (objects.Stream(font.Entries.GetValueOrDefault("ToUnicode")) is { } map)
            ReadUnicode(objects.Decode(map), syntax, ref remainingFontMappings, allowInvalidToUnicodeText);
    }

    internal Glyph Read(ref Span<byte> bytes)
    {
        int length = composite ? 2 : 1;
        if (bytes.Length < length) throw Bad("Incomplete font character code.");
        int code = composite ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : bytes[0];
        bytes = bytes[length..];
        if (!unicode.TryGetValue(code, out string? value) && !composite && !differences.TryGetValue(code, out value))
            value = SimpleCharacter(code);
        bool hasUnicodeMapping = value is not null;
        value ??= "\uFFFD";
        int lo = 0, hi = widths.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            var range = widths[mid];
            if (code < range.First) hi = mid - 1;
            else if (code > range.Last) lo = mid + 1;
            else return new(value, range.Widths?[code - range.First] ?? range.Width, !composite && code == 32, hasUnicodeMapping);
        }
        return new(value, standardFont == null ? defaultWidth : StandardWidth(standardFont, code), !composite && code == 32, hasUnicodeMapping);
    }

    private void ReadCidWidths(IReadOnlyList<PdfValue> entries, PdfInspectionObjects objects)
    {
        int i = 0;
        while (i < entries.Count)
        {
            int first = Code(objects.Resolve(entries[i++]) ?? throw Bad("Missing first CID."));
            if (i == entries.Count) throw Bad("Incomplete CID width entry.");
            if (objects.Resolve(entries[i++]) is PdfArray list) AddWidths(first, list.Items, objects);
            else
            {
                int last = Code(objects.Resolve(entries[i - 1]) ?? throw Bad("Missing last CID."));
                if (last < first || i == entries.Count) throw Bad("Invalid CID width range.");
                widths.Add(new(first, last, PdfPageInterpreter.Number(objects.Resolve(entries[i++]) ?? throw Bad("Missing CID width."))));
            }
        }
    }

    private void AddWidths(int first, IReadOnlyList<PdfValue> values, PdfInspectionObjects objects)
    {
        if (values.Count == 0) return;
        if (values.Count - 1 > 65535 - first) throw Bad("Font width range exceeds character space.");
        var result = new double[values.Count];
        for (int i = 0; i < result.Length; i++) result[i] = PdfPageInterpreter.Number(objects.Resolve(values[i]) ?? throw Bad("Missing width."));
        widths.Add(new(first, first + values.Count - 1, 0, result));
    }

    private void ReadDifferences(PdfArray array)
    {
        int code = -1;
        foreach (var item in array.Items)
        {
            if (item is PdfInteger { Value: >= 0 and < 256 } position) code = (int)position.Value;
            else if (code is >= 0 and < 256 && item is PdfName n) differences[code++] = GlyphName(n.Value);
            else throw Bad("Invalid Differences array.");
        }
    }

    private void ReadUnicode(ReadOnlyMemory<byte> data, PdfSyntax shared, ref int remainingMappings, bool allowInvalidToUnicodeText)
    {
        // The CMap prologue is PostScript. Interpret only its bounded bfchar and bfrange blocks.
        // Skip compound values lexically, so a comment or literal string cannot start a block.
        using var tokens = shared.DecodedSlice(data);
        int count = 0;
        while (!tokens.AtEnd())
        {
            long pos = tokens.Position;
            string token = tokens.ReadToken();
            if (token is "(" or "<" or "<<" or "[" or "/")
            {
                tokens.Position = pos;
                tokens.ReadValue();
            }
            else if (token is "beginbfchar" or "beginbfrange")
            {
                if (count < 0 || count > 65_536) throw Bad("Invalid ToUnicode block size.");
                bool range = token == "beginbfrange";
                for (int i = 0; i < count; i++)
                {
                    shared.Cancellation.ThrowIfCancellationRequested();
                    var (first, width) = Source(tokens.ReadValue());
                    var (last, endWidth) = range ? Source(tokens.ReadValue()) : (first, width);
                    if (endWidth != width || last < first) throw Bad("Invalid ToUnicode range.");
                    int length = last - first + 1;
                    if (length > 65_536 - unicode.Count || length > remainingMappings) throw PdfPageInterpreter.Limit("Too many ToUnicode mappings.");
                    remainingMappings -= length;
                    var dst = tokens.ReadValue();
                    if (range && dst is PdfArray list)
                    {
                        if (list.Items.Count != length) throw Bad("Invalid ToUnicode destination array.");
                        for (int j = 0; j < length; j++) unicode[first + j] = Destination(list.Items[j], allowInvalidToUnicodeText);
                    }
                    else if (length == 1)
                    {
                        // An explicit empty string consumes one glyph without adding searchable text.
                        // Keep the entry so a simple font cannot fall back to its base encoding.
                        unicode[first] = Destination(dst, allowInvalidToUnicodeText);
                    }
                    else
                    {
                        if (dst is not PdfString { Bytes.Length: > 0 and <= 256 } s || (s.Bytes.Length & 1) != 0)
                            throw Bad("Invalid ToUnicode destination string.");
                        // PDF increments the final byte(s) in big-endian order for successive source codes.
                        if (s.Bytes.Length > 4) throw Unsupported("Long sequential ToUnicode range.");
                        for (int code = first; code <= last; code++)
                        {
                            if ((code & 255) == 0) shared.Cancellation.ThrowIfCancellationRequested();
                            unicode[code] = Destination(s, allowInvalidToUnicodeText);
                            if (code != last) Increment(s.Bytes);
                        }
                    }
                }
                tokens.RequireKeyword(range ? "endbfrange" : "endbfchar");
            }
            else if (token == "usecmap") throw Unsupported("Inherited ToUnicode CMaps are unsupported.");
            count = int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : -1;
        }
    }

    private static void Increment(byte[] bytes)
    {
        for (int i = bytes.Length - 1; i >= 0; --i) if (++bytes[i] != 0) return;
        throw Bad("ToUnicode destination overflow.");
    }
    private static (int Code, int Width) Source(PdfValue value) => value switch
    {
        PdfString { Bytes.Length: 1 } s => (s.Bytes[0], 1),
        PdfString { Bytes.Length: 2 } s => (BinaryPrimitives.ReadUInt16BigEndian(s.Bytes), 2),
        _ => throw Unsupported("Unsupported ToUnicode source code width.")
    };
    private static string? Destination(PdfValue value, bool allowInvalidToUnicodeText)
    {
        if (value is not PdfString { Bytes.Length: <= 256 } s || (s.Bytes.Length & 1) != 0)
            throw Bad("Invalid ToUnicode destination string.");

        // Validate the entire destination without throwing per invalid code in a large sequential range.
        Span<char> text = stackalloc char[s.Bytes.Length / 2];
        for (int i = 0; i < text.Length; i++)
            text[i] = (char)BinaryPrimitives.ReadUInt16BigEndian(s.Bytes.AsSpan(2 * i));
        for (int i = 0; i < text.Length;)
        {
            if (Rune.DecodeFromUtf16(text[i..], out _, out int consumed) != OperationStatus.Done)
            {
                if (allowInvalidToUnicodeText) return null;
                throw Bad("Invalid UTF-16BE in ToUnicode destination.");
            }
            i += consumed;
        }
        return new string(text);
    }

    private string? SimpleCharacter(int code)
    {
        if (simpleEncoding == "WinAnsiEncoding")
        {
            return WinAnsiCharacter(code).ToString();
        }
        if (simpleEncoding == "MacRomanEncoding") return MacRomanCharacter(code)?.ToString();
        if (code is >= 32 and <= 126) return ((char)code).ToString();
        throw Unsupported("Missing Unicode mapping for a non-ASCII simple font character.");
    }

    internal static char WinAnsiCharacter(int code)
    {
        const string high = "€•‚ƒ„…†‡ˆ‰Š‹Œ•Ž••‘’“”•–—˜™š›œ•žŸ";
        return code is >= 128 and <= 159 ? high[code - 128] : (char)code;
    }

    internal static char? MacRomanCharacter(int code)
    {
        // ISO 32000-1 Annex D.2. The Mac OS extensions in table 115 are undefined in PDF MacRoman.
        const string high = "ÄÅÇÉÑÖÜáàâäãåçéè" + "êëíìîïñóòôöõúùûü" +
            "†°¢£§•¶ß®©™´¨\0ÆØ" + "\0±\0\0¥µ\0\0\0\0\0ªº\0æø" +
            "¿¡¬\0ƒ\0\0«»…\u00a0ÀÃÕŒœ" + "–—“”‘’÷\0ÿŸ⁄¤‹›ﬁﬂ" +
            "‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔ" + "\0ÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";
        if (code < 128) return code is >= 32 and < 127 ? (char)code : null;
        char value = high[code - 128];
        return value == '\0' ? null : value;
    }

    private static string? GlyphName(string name)
    {
        if (name.Length == 1) return name;
        if (name.Length == 7 && name.StartsWith("uni", StringComparison.Ordinal) &&
            ushort.TryParse(name.AsSpan(3), System.Globalization.NumberStyles.HexNumber, null, out var c)) return ((char)c).ToString();
        return name switch
        {
            "space" => " ",
            "period" => ".",
            "comma" => ",",
            "colon" => ":",
            "semicolon" => ";",
            "hyphen" => "-",
            "endash" => "–",
            "emdash" => "—",
            "slash" => "/",
            "less" => "<",
            "greater" => ">",
            "equal" => "=",
            "zero" => "0",
            "one" => "1",
            "two" => "2",
            "three" => "3",
            "four" => "4",
            "five" => "5",
            "six" => "6",
            "seven" => "7",
            "eight" => "8",
            "nine" => "9",
            "Euro" => "€",
            "germandbls" => "ß",
            "fi" => "ﬁ",
            "fl" => "ﬂ",
            "adieresis" => "ä",
            "odieresis" => "ö",
            "udieresis" => "ü",
            "Adieresis" => "Ä",
            "Odieresis" => "Ö",
            "Udieresis" => "Ü",
            _ => null
        };
    }

    private static double StandardWidth(string name, int code)
    {
        if (name.StartsWith("Courier", StringComparison.Ordinal)) return 600;
        // Adobe standard-font metrics in 1/1000 em for ASCII Helvetica.
        ReadOnlySpan<short> helvetica = [278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,
            556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,1015,667,667,722,722,667,611,
            778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,
            469,556,333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,
            556,500,722,500,500,500,334,260,334,584];
        if (name is "Helvetica" or "Helvetica-Oblique" && code is >= 32 and <= 126) return helvetica[code - 32];
        throw Unsupported("Missing metrics for a simple font character.");
    }

    private static int Code(PdfValue value) => value is PdfInteger { Value: >= 0 and <= 65535 } i ? (int)i.Value : throw Bad("Invalid font character code.");
    private static double NumberOr(PdfValue? value, double fallback) => value is null or PdfNull ? fallback : PdfPageInterpreter.Number(value);
    private static PdfException Bad(string message) => PdfPageInterpreter.Bad(message);
    private static PdfException Unsupported(string message) => new(PdfErrorCode.UnsupportedFeature, message);
}
