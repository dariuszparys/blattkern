using Blattkern;
using static TestFontFile;

internal static partial class FontMeasurementChecks
{
    private static void CheckFontSubsets(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(lato);
        var first = document.AddPage(100, 100);
        first.DrawText(font, 12, "A", 10, 10);
        byte[] before = document.Finish();
        document.MeasureText(font, 12, "€");
        Check(before.AsSpan().SequenceEqual(document.Finish()), "Measured glyphs entered the subset.");
        byte[] one = font.Font.PageProgram(['A']).Program.ToArray();
        Check(FontPrograms(before).Single().AsSpan().SequenceEqual(one) && TrueTypeFont.Parse(one).GlyphId('€') == 0,
            "The first snapshot must contain only the first page's subset.");
        // Lato's .notdef and A have advances of 1063 and 1354 units.
        int hhea = Table(one, "hhea");
        Check(U16(one, hhea + 10) == 1354 && U16(one, hhea + 12) == 6 &&
            U16(one, hhea + 14) == 6 && U16(one, hhea + 16) == 1348 &&
            U16(one, Table(one, "OS/2") + 2) == 1209, "Horizontal metrics include discarded glyphs.");
        Check(one.AsSpan(Table(one, "head") + 36, 8).SequenceEqual(lato.AsSpan(Table(lato, "head") + 36, 8)),
            "Changing the original face bounds can change rasterization.");
        CheckEmptyOutlines(lato);
        CheckCompressedGlyphMap(lato);

        var second = document.AddPage(100, 100);
        second.DrawText(font, 12, "€  \u00a0ü", 10, 20);
        byte[] after = document.Finish();
        byte[] both = font.Font.PageProgram(['A', '€', ' ', '\u00a0', 'ü']).Program.ToArray();
        Check(FontPrograms(after).Single().AsSpan().SequenceEqual(both) &&
            FontPrograms(before).Single().AsSpan().SequenceEqual(one) && after.AsSpan().SequenceEqual(document.Finish()),
            "Finish must rebuild a single shared subset without changing earlier snapshots.");
        Check(Edit(both, _ => { }).AsSpan().SequenceEqual(both), "Subset table or font checksum mismatch.");
        var embedded = TrueTypeFont.Parse(both);
        foreach (char c in "A€ \u00a0ü")
            Check(embedded.GlyphId(c) != 0 &&
                embedded.AdvanceWidth(embedded.GlyphId(c)) == font.Font.AdvanceWidth(font.Font.GlyphId(c)),
                $"The subset lost a glyph or advance for U+{(int)c:X4}.");
        Check(embedded.GlyphId(' ') == embedded.GlyphId('\u00a0'), "Space aliases must share one outline.");
        using var pdf = PdfDocument.Open(after);
        Check(string.Concat(pdf.ReadPageEvidence().SelectMany(p => p.Glyphs).Select(g => g.Unicode)) == "A€  \u00a0ü",
            "The shared subset must recover the exact text of both pages.");

        // Registering the same bytes again gives a separate handle with its own used characters.
        var other = document.RegisterFont(lato);
        first.DrawText(other, 12, "A", 10, 30);
        byte[] separate = document.Finish();
        var programs = FontPrograms(separate);
        Check(programs.Count == 2 && programs.Any(p => p.AsSpan().SequenceEqual(one)) &&
            programs.Any(p => p.AsSpan().SequenceEqual(both)),
            "Independent handles must retain separate document-wide subsets.");

        foreach (int flags in new[] { 0x0100, 0x0104, 0x0108 })
        {
            byte[] full = Edit(lato, data => Put16(data, Table(data, "OS/2") + 8, flags));
            var builder = new PdfDocumentBuilder();
            builder.AddPage(100, 100).DrawText(builder.RegisterFont(full), 10, "€", 1, 2);
            byte[] result = builder.Finish();
            var (header, program) = FontStreams(result, "FontFile2").Single();
            Check(header.Entries["Filter"] is PdfName { Value: "FlateDecode" } && program.AsSpan().SequenceEqual(full) &&
                result.AsSpan().IndexOf("/FontName /Lato-Regular "u8) >= 0 &&
                result.AsSpan().IndexOf("stream\n\0\0\x01\x68\nendstream"u8) >= 0,
                "No-subsetting must preserve the full program, name and original euro GID 360.");
        }

        var legacy = TrueTypeFont.Parse(Edit(lato, data =>
        {
            Put16(data, Table(data, "OS/2"), 1);
            Put16(data, Table(data, "OS/2") + 8, 0x0100);
        }));
        Check(legacy.PageProgram(['A']).Remap is not null, "Legacy OS/2 versions must ignore bit 8.");

        // A short loca plus a single repeated advance with individually stored side bearings.
        byte[] compact = Edit(one, data =>
        {
            int loca = Table(data, "loca"), count = U16(data, Table(data, "maxp") + 4);
            for (int i = 0; i <= count; i++) Put16(data, loca + 2 * i, (int)U32(data, loca + 4 * i) / 2);
            Put16(data, Table(data, "head") + 50, 0);
            Put16(data, Table(data, "hhea") + 34, 1);
            Put16(data, Table(data, "hmtx") + 4, -17);
        });
        var repeated = TrueTypeFont.Parse(compact);
        byte[] rebuilt = repeated.PageProgram(['A']).Program.ToArray();
        int metric = Table(rebuilt, "hmtx") + 4 * TrueTypeFont.Parse(rebuilt).GlyphId('A');
        Check(U16(rebuilt, metric) == repeated.AdvanceWidth(0) && (short)U16(rebuilt, metric + 2) == -17,
            "The subset must retain the shared advance and the glyph's own left side bearing.");
    }

    private static void CheckCompressedGlyphMap(byte[] lato)
    {
        // Give every printable ASCII character the same glyph. The PDF still
        // needs distinct CIDs, but their repeated glyph IDs should compress.
        string aliases = new(Enumerable.Range(32, 95).Select(i => (char)i).ToArray());
        byte[] map = Map12(aliases.Select(c => ((uint)c, (uint)c, 3u)).ToArray());
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(WithCmap(lato, (3, 10, map)));
        document.AddPage(1000, 100).DrawText(font, 10, aliases, 1, 2);
        var (dict, decoded) = FontStreams(document.Finish(), "CIDToGIDMap").Single();
        byte[] expected = new byte[2 * (1 + aliases.Length)];
        for (int i = 3; i < expected.Length; i += 2) expected[i] = 1;
        Check(dict.Entries["Filter"] is PdfName { Value: "FlateDecode" } && decoded.AsSpan().SequenceEqual(expected),
            "The repeated CIDToGIDMap must compress losslessly.");
    }

    private static List<byte[]> FontPrograms(byte[] snapshot) =>
        FontStreams(snapshot, "FontFile2").Select(stream => stream.Bytes).ToList();

    private static IEnumerable<(PdfDictionary Dict, byte[] Bytes)> FontStreams(byte[] snapshot, string entry)
    {
        using var source = new ReadOnlyPdfMemory(snapshot);
        using var syntax = new PdfSyntax(source, PdfOpenOptions.Default.MaximumParsedValues, default);
        var index = new PdfIndex(syntax, default);
        foreach (var reference in index.LiveReferences())
        {
            if (index.Resolve(reference, syntax).Value is not PdfDictionary dict ||
                dict.Entries.GetValueOrDefault(entry) is not PdfRef target) continue;
            var stream = index.Resolve(target, syntax);
            var header = (PdfDictionary)stream.Value;
            using var decoded = new MemoryStream();
            PdfStreams.CopyDecoded(stream, syntax, r => index.Resolve(r, syntax), decoded);
            if (entry == "FontFile2")
                Check(header.Entries["Length1"] is PdfInteger size && decoded.Length == size.Value,
                    "Length1 must give the decoded font length.");
            yield return (header, decoded.ToArray());
        }
    }

    private static void CheckEmptyOutlines(byte[] lato)
    {
        // Give .notdef an empty glyph and move its outline to the unused glyph 1.
        byte[] source = Edit(lato, data => Put32(data, Table(data, "loca") + 4, 0));
        var builder = new PdfDocumentBuilder();
        var font = builder.RegisterFont(source);
        const string spaces = "  \u00a0 ";
        builder.AddPage(100, 100).DrawText(font, 12, spaces, 1, 2);
        byte[] subset = font.Font.PageProgram([' ', '\u00a0']).Program.ToArray();
        Check(U32(subset, DirectoryEntry(subset, "glyf") + 12) > 0 &&
            subset.AsSpan(Table(subset, "loca"), 12).IndexOfAnyExcept((byte)0) < 0,
            "All-empty outlines require a nonempty glyf table with no addressable glyph data.");
        Check(U16(subset, Table(subset, "hhea") + 10) == 1063 &&
            subset.AsSpan(Table(subset, "hhea") + 12, 6).IndexOfAnyExcept((byte)0) < 0,
            "Blank glyphs contribute advances but no ink bounds.");
        byte[] result = builder.Finish();
        using var pdf = PdfDocument.Open(result);
        Check(FontPrograms(result).Single().AsSpan().SequenceEqual(subset) &&
            string.Concat(pdf.ReadPageEvidence().Single().Glyphs.Select(g => g.Unicode)) == spaces,
            "A whitespace-only subset must preserve space aliases.");
    }
}
