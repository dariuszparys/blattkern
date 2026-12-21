namespace Blattkern;

// The encoding chooses the glyph to paint. ToUnicode supplies separate text evidence
// and must never be used to infer which glyph the supplied program would draw.
internal sealed class PdfSimpleEncoding(string? baseEncoding)
{
    private readonly Dictionary<int, string?> differences = [];
    internal bool HasDifferences => differences.Count != 0;

    internal static PdfSimpleEncoding Read(PdfInspectionObjects objects, PdfDictionary font) =>
        Parse(objects, font, forEmbedding: false) ?? throw PdfPageInterpreter.Bad("Invalid Differences array.");

    internal static PdfSimpleEncoding? ForEmbedding(PdfInspectionObjects objects, PdfDictionary font)
    {
        try { return Parse(objects, font, forEmbedding: true); }
        catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf) { return null; }
    }

    private static PdfSimpleEncoding? Parse(PdfInspectionObjects objects, PdfDictionary font, bool forEmbedding)
    {
        var encoding = font.Entries.GetValueOrDefault("Encoding");
        if (encoding is PdfRef reference)
        {
            var indirect = objects.Indirect(reference);
            if (forEmbedding && indirect.StreamOffset is not null) return null;
            encoding = indirect.Value;
        }
        var dictionary = encoding as PdfDictionary;
        string? name = (encoding as PdfName)?.Value ?? objects.Name(dictionary, "BaseEncoding");
        if (forEmbedding && name is not ("WinAnsiEncoding" or "MacRomanEncoding")) return null;

        var result = new PdfSimpleEncoding(name);
        if (dictionary is null || !dictionary.Entries.TryGetValue("Differences", out var entry)) return result;
        if (objects.Resolve(entry) is not PdfArray array) return forEmbedding ? null : result;

        // A byte encoding can assign at most 256 names with one start code per name.
        if (forEmbedding && array.Items.Count is 0 or > 512) return null;
        int code = -1;
        bool needsName = false;
        foreach (var item in array.Items)
        {
            if (item is PdfInteger { Value: >= 0 and < 256 } position)
            {
                if (forEmbedding && needsName) return null;
                code = (int)position.Value;
                needsName = true;
            }
            else if (code is >= 0 and < 256 && item is PdfName glyph)
            {
                string? character = AdobeGlyphList.SingleCharacter(glyph.Value);
                if (forEmbedding && (character is null || result.differences.ContainsKey(code))) return null;
                result.differences[code++] = character ?? ReadGlyphName(glyph.Value);
                needsName = false;
            }
            else return null;
        }
        return forEmbedding && needsName ? null : result;
    }

    // Reading also recognizes literal characters and uniXXXX names. Neither convention
    // establishes membership in the Adobe Glyph List for PDF/A embedding.
    private static string? ReadGlyphName(string name)
    {
        if (name.Length == 1) return name;
        if (name.Length == 7 && name.StartsWith("uni", StringComparison.Ordinal) &&
            ushort.TryParse(name.AsSpan(3), System.Globalization.NumberStyles.HexNumber, null, out var c)) return ((char)c).ToString();
        return null;
    }

    internal string? Character(int code)
    {
        if (differences.TryGetValue(code, out string? character)) return character;
        if (baseEncoding == "WinAnsiEncoding") return WinAnsiCharacter(code).ToString();
        if (baseEncoding == "MacRomanEncoding") return MacRomanCharacter(code)?.ToString();
        if (code is >= 32 and <= 126) return ((char)code).ToString();
        throw new PdfException(PdfErrorCode.UnsupportedFeature, "Missing Unicode mapping for a non-ASCII simple font character.");
    }

    internal (char Text, char Glyph)? Mapping(byte code)
    {
        if (differences.TryGetValue(code, out string? text))
            return text is { Length: 1 } ? (text[0], text[0]) : null;
        if (code < 32 || code == 127) return null;
        char? value = baseEncoding == "WinAnsiEncoding" ? WinAnsiCharacter(code) : MacRomanCharacter(code);
        if (value is not char character) return null;
        // Annex D.2 uses space and hyphen at the duplicate positions in the base
        // encodings. An explicit glyph name above always selects its own character.
        return (character, character switch { '\u00a0' => ' ', '\u00ad' => '-', _ => character });
    }

    private static char WinAnsiCharacter(int code)
    {
        const string high = "€•‚ƒ„…†‡ˆ‰Š‹Œ•Ž••‘’“”•–—˜™š›œ•žŸ";
        return code is >= 128 and <= 159 ? high[code - 128] : (char)code;
    }

    private static char? MacRomanCharacter(int code)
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
}
