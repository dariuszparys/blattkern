using System.Globalization;

namespace Blattkern;

// Adobe Glyph List 2.0, unmodified glyphlist.txt from adobe-type-tools/agl-aglfn
// commit 4036a9ca80a62f64f9de4f7321a9a045ad0ecfd6. See NOTICE for the license.
internal static class AdobeGlyphList
{
    private static readonly Dictionary<string, string> characters = Load();

    internal static string? SingleCharacter(string name) => characters.GetValueOrDefault(name);

    private static Dictionary<string, string> Load()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = typeof(AdobeGlyphList).Assembly.GetManifestResourceStream("Blattkern.glyphlist.txt")!;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#')) continue;
            int separator = line.IndexOf(';');
            // A sequence cannot select one glyph through the Microsoft Unicode BMP cmap.
            if (line.Length - separator != 5) continue;
            var value = ushort.Parse(line.AsSpan(separator + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            result.Add(line[..separator], ((char)value).ToString());
        }
        return result;
    }
}
