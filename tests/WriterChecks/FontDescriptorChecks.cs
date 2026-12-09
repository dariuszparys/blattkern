using Blattkern;
using static TestFontFile;

internal static class FontDescriptorChecks
{
    internal static void Run(byte[] lato)
    {
        var descriptor = TrueTypeFont.Parse(lato).Descriptor;
        if (descriptor != new TrueTypeFontDescriptor("Lato-Regular", 4,
                -546.5m, -268.5m, 1342.5m, 1078.5m, 987, -213, 716.5m, 0, 69.5m))
            throw new InvalidDataException($"Unexpected Lato descriptor: {descriptor}.");

        var legacy = Edit(lato, font =>
        {
            Put16(font, Table(font, "OS/2"), 0); // No sCapHeight field. Use the H outline.
            Put32(font, DirectoryEntry(font, "OS/2") + 12, 68);
            int post = Table(font, "post");
            Put32(font, post + 4, unchecked((uint)(-12 * 65536 - 32768))); // −12.5 in signed 16.16
            Put32(font, post + 12, 1);
        });
        var italic = TrueTypeFont.Parse(legacy).Descriptor;
        if (italic is not { Flags: 69, ItalicAngle: -12.5m, CapHeight: 716.5m })
            throw new InvalidDataException($"Unexpected legacy italic descriptor: {italic}.");

        byte[] escaped = Edit(lato, font =>
        {
            int name = Table(font, "name");
            int storage = name + U16(font, name + 4);
            int count = U16(font, name + 2);
            for (int i = 0; i < count; i++)
            {
                int record = name + 6 + 12 * i;
                if (U16(font, record + 6) != 6) continue;
                if (U16(font, record) == 1) Put16(font, record + 6, 0); // Keep only the Windows name.
                else font[storage + U16(font, record + 10) + 1] = (byte)'#';
            }
        });
        if (TrueTypeFont.Parse(escaped).Descriptor.PostScriptName != "#23ato-Regular")
            throw new InvalidDataException("A literal # in a PostScript name must be escaped in PDF.");

        byte[] unnamed = Edit(lato, font => Put16(font, Table(font, "name") + 2, 0));
        string fallback = TrueTypeFont.Parse(unnamed).Descriptor.PostScriptName;
        if (!fallback.StartsWith("Blattkern-", StringComparison.Ordinal) ||
            TrueTypeFont.Parse(unnamed).Descriptor.PostScriptName != fallback)
            throw new InvalidDataException("A nameless font requires a deterministic PDF font name.");
    }
}
