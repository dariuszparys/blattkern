using System.Text;

namespace Blattkern;

internal sealed partial class TrueTypeFont
{
    // Called only for a supplied simple font after an exact PostScript match failed.
    internal bool MatchesFamilyAlias(string name)
    {
        const string boldSuffix = ",Bold";
        bool bold = name.EndsWith(boldSuffix, StringComparison.Ordinal);
        var family = bold ? name.AsSpan(..^boldSuffix.Length) : name.AsSpan();
        if (family.IsEmpty || family.Contains(',') || HasSubsetTag(family)) return false;

        var os2 = Table("OS/2").Span;
        int selection = U16(os2, 62);
        const int italic = 1, emboldened = 32, regular = 64, oblique = 512;
        // REGULAR is optional for an upright face, but cannot coexist with BOLD.
        if ((selection & (italic | oblique)) != 0 || Descriptor.ItalicAngle != 0 ||
            (selection & emboldened) != (bold ? emboldened : 0) || (bold && (selection & regular) != 0) ||
            U16(os2, 4) != (bold ? 700 : 400) || (U16(Table("head").Span, 44) & 3) != (bold ? 1 : 0))
            return false;

        string postScriptName = UnescapedPostScriptName;
        return !HasSubsetTag(postScriptName) && MatchesNames(family, bold ? "Bold" : "Regular", postScriptName);

        static bool HasSubsetTag(ReadOnlySpan<char> value) =>
            value.Length >= 7 && value[6] == '+' && !value[..6].ContainsAnyExceptInRange('A', 'Z');
    }

    private bool MatchesNames(ReadOnlySpan<char> family, string style, string postScriptName)
    {
        var names = Table("name").Span;
        int count = U16(names, 2), storage = U16(names, 4);
        // Name records can reuse the same storage. Bound the total string work to one font's worth of bytes.
        int remaining = Program.Length;
        bool hasPostScriptName = false;
        var pairs = new Dictionary<(int Platform, int Encoding, int Language), int>();
        for (int i = 0; i < count; i++)
        {
            var record = names.Slice(6 + i * 12, 12);
            int id = U16(record, 6);
            if (id is not (1 or 2 or 6 or 16 or 17)) continue;
            int platform = U16(record, 0), encoding = U16(record, 2), language = U16(record, 4);
            int size = NameCharacterSize(platform, encoding);
            if (size == 0) continue;
            // PostScript names are language-independent. Localized family and style strings can differ.
            if (id != 6)
            {
                bool? relevant = EnglishOrNeutral(names, platform, language, ref remaining);
                if (relevant is null) return false;
                if (relevant == false) continue;
            }
            ReadOnlySpan<char> expected = id switch
            {
                1 or 16 => family,
                2 or 17 => style,
                _ => postScriptName
            };
            int offset = storage + U16(record, 10), length = U16(record, 8);
            if (offset > names.Length - length || length != expected.Length * size || length > remaining) return false;
            remaining -= length;
            for (int j = 0; j < expected.Length; j++)
            {
                int value = size == 2 ? U16(names, offset + 2 * j) : names[offset + j];
                if (value != expected[j] || (size == 1 && value > 127)) return false;
            }

            if (id == 6) hasPostScriptName = true;
            if (id is 1 or 2)
            {
                var key = (platform, encoding, language);
                pairs[key] = pairs.GetValueOrDefault(key) | id;
            }
        }
        // Do not assemble a pair from unrelated records or rely on the writer's generated name.
        return hasPostScriptName && pairs.ContainsValue(1 | 2);
    }

    private static bool? EnglishOrNeutral(ReadOnlySpan<byte> names, int platform, int language, ref int remaining)
    {
        // Language zero includes Macintosh English. Windows locales share a ten-bit primary language ID.
        if (language < 0x8000) return language == 0 || (platform == 3 && (language & 0x3ff) == 9);

        // Format 1 can instead reference a UTF-16BE language tag. CheckNameHeader validated the directory.
        int directory = 6 + 12 * U16(names, 2), index = language - 0x8000;
        if (U16(names, 0) != 1 || index >= U16(names, directory)) return null;
        int entry = directory + 2 + 4 * index;
        int length = U16(names, entry), offset = U16(names, 4) + U16(names, entry + 2);
        if (length == 0 || (length & 1) != 0 || offset > names.Length - length || length > remaining) return null;
        remaining -= length;
        string tag = Encoding.BigEndianUnicode.GetString(names.Slice(offset, length));
        return tag.Equals("en", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase)
            || tag.Equals("und", StringComparison.OrdinalIgnoreCase);
    }
}
