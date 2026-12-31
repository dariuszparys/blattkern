using System.Security.Cryptography;
using System.Text;
using Blattkern;
using static TestFontFile;

internal static partial class FontMeasurementChecks
{
    internal static void Run(string fixturesDirectory)
    {
        byte[] lato = File.ReadAllBytes(Path.Combine(fixturesDirectory, "fonts", "Lato-Regular.ttf"));
        Check(Convert.ToHexStringLower(SHA256.HashData(lato)) ==
            "d636e4683231f931eda222d588e944d082bfd3bdba02f928bee461c0f185b251", "Lato fixture digest changed.");
        CheckMeasurements(lato);
        FontDescriptorChecks.Run(lato);
        CheckFontSubsets(lato);
        CheckTextDrawing(lato);
        CheckCompositeAttachments(lato);
        CheckMaps(lato);
        CheckRounding(lato);
        CheckRegistrationErrors(lato);
        CheckBitmapFonts(lato);
        CheckLimits(lato);
    }

    private static void CheckMeasurements(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        byte[] source = (byte[])lato.Clone();
        var font = document.RegisterFont(source);
        Array.Clear(source);
        Metrics(document.MeasureText(font, 12, "Wi Müller €"), 62.610, 11.844, -2.556);
        Metrics(document.MeasureText(font, 12, "ÄÖÜäöüßẞ"), 61.476, 11.844, -2.556);
        Metrics(document.MeasureText(font, 12, " \u00a0 "), 9.216, 11.844, -2.556);
        Metrics(document.MeasureText(font, 12, ""), 0, 11.844, -2.556);
        // Verify the point size itself is rounded to six places before scaling the metrics.
        Metrics(document.MeasureText(font, 0.0234375, "A"), 0.015868, 0.023133, -0.004992);
        string repertoire = string.Concat(Enumerable.Range(0x20, 0x7f - 0x20)
            .Concat(Enumerable.Range(0xa0, 0xad - 0xa0)).Concat(Enumerable.Range(0xae, 0x100 - 0xae))
            .Select(c => (char)c)) + "ẞ–—‘’‚“”„…€";
        Check(document.MeasureText(font, 10, repertoire).Advance > 0, "Full supported repertoire.");

        TextError(() => document.MeasureText(font, 12, "Mu\u0308ller"), PdfTextError.UnsupportedScalar, 2, 0x0308);
        foreach (char c in new[] { '\n', '\u007f', '\u00ad' })
            TextError(() => document.MeasureText(font, 12, "a" + c), PdfTextError.UnsupportedScalar, 1, c);
        TextError(() => document.MeasureText(font, 12, "A😀"), PdfTextError.UnsupportedScalar, 1, 0x1f600);
        TextError(() => document.MeasureText(font, 12, "A\ud800a"), PdfTextError.MalformedUtf16, 1, 0xd800);
        TextError(() => document.MeasureText(font, 12, "A\udfff"), PdfTextError.MalformedUtf16, 1, 0xdfff);
        TextError(() => document.MeasureText(font, 12, "\u00ad\ud800"), PdfTextError.UnsupportedScalar, 0, 0xad);

        Check(Expect<ArgumentNullException>(() => document.MeasureText(null!, 12, "")).ParamName == "font", "Null font.");
        Check(Expect<ArgumentNullException>(() => document.MeasureText(font, 12, null!)).ParamName == "text", "Null text.");
        var other = new PdfDocumentBuilder();
        var foreign = other.RegisterFont(lato);
        Check(Expect<ArgumentException>(() => document.MeasureText(foreign, 12, "")).ParamName == "font", "Foreign handle.");
        foreach (double size in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1, 0,
                     0.00000049, 14_400.0000001 })
            Check(Expect<ArgumentOutOfRangeException>(() => document.MeasureText(font, size, "")).ParamName == "pointSize",
                "Invalid point size.");

        var page = document.AddPage(100, 100);
        byte[] blank = document.Finish();
        for (int i = 0; i < 4097; i++) document.MeasureText(font, 12, "A");
        Check(blank.AsSpan().SequenceEqual(document.Finish()), "Measurement changed the serialized page.");
        page.DrawLine(0, 0, 1, 1, 1);
        var reference = new PdfDocumentBuilder();
        reference.RegisterFont(lato);
        reference.AddPage(100, 100).DrawLine(0, 0, 1, 1, 1);
        Check(reference.Finish().AsSpan().SequenceEqual(document.Finish()), "Measurements changed later drawing.");

        page.DrawText(font, 10, repertoire, 0, 12);
        using var pdf = PdfDocument.Open(document.Finish());
        var glyphs = pdf.ReadPageEvidence().Single().Glyphs;
        Check(string.Concat(glyphs.Select(g => g.Unicode)) == repertoire, "The complete repertoire must round-trip through ToUnicode.");
    }

    private static void CheckMaps(byte[] lato)
    {
        // Levels are in ascending priority and map 'A' to Lato's A, i, W and space glyphs.
        (int, int, byte[])[] levels = [(0, 3, Map4('A', 3)), (3, 1, Map4('A', 98, indirect: true)),
            (0, 4, Map12(('A', 'A', 41))), (3, 10, Map12(('A', 'B', 2)))];
        double[] advances = [8.124, 2.880, 12.426, 3.072];
        for (int i = 0; i < levels.Length; i++)
        {
            var document = new PdfDocumentBuilder();
            var font = document.RegisterFont(WithCmap(lato, levels[..(i + 1)]));
            Metrics(document.MeasureText(font, 12, "A"), advances[i], 11.844, -2.556);
            if (i == levels.Length - 1)
                Metrics(document.MeasureText(font, 12, "B"), 8.124, 11.844, -2.556); // second glyph in a group
        }

        var partial = new PdfDocumentBuilder();
        var chosen = partial.RegisterFont(WithCmap(lato, (3, 1, Map4('€', 360)),
            (3, 10, Map12((' ', ' ', 2), ('9', '9', 406), ('A', 'A', 0)))));
        TextError(() => partial.MeasureText(chosen, 12, "9 €"), PdfTextError.MissingGlyph, 2, 0x20ac);
        TextError(() => partial.MeasureText(chosen, 12, "A"), PdfTextError.MissingGlyph, 0, 'A');

        // A zero in glyphIdArray bypasses the segment delta, even when it is nonzero.
        var indirect = partial.RegisterFont(WithCmap(lato, (3, 1, Map4('A', 1, indirect: true))));
        TextError(() => partial.MeasureText(indirect, 12, "A"), PdfTextError.MissingGlyph, 0, 'A');

        var repeatedAdvance = partial.RegisterFont(Edit(lato, bytes =>
        {
            Put16(bytes, Table(bytes, "hhea") + 34, 3);
            Put32(bytes, DirectoryEntry(bytes, "hmtx") + 12, 3 * 4 + (3023 - 3) * 2);
        }));
        Metrics(partial.MeasureText(repeatedAdvance, 12, "Wi"), 6.144, 11.844, -2.556);
    }

    private static void CheckRounding(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(Edit(lato, bytes =>
        {
            Put16(bytes, Table(bytes, "head") + 18, 2048);
            Put16(bytes, Table(bytes, "hhea") + 4, 16);
            Put16(bytes, Table(bytes, "hhea") + 6, -48);
            Put16(bytes, Table(bytes, "hmtx") + 4 * 3, 2); // A's normalized width is 0.9765625.
            Put16(bytes, Table(bytes, "hmtx") + 4 * 98, 6); // i's is 2.9296875.
        }));
        Metrics(document.MeasureText(font, 1, ""), 0, 0.007812, -0.023438);
        Metrics(document.MeasureText(font, 14_400, new string('A', 4096)), 57599.970509, 112.5, -337.5);
        Metrics(document.MeasureText(font, 14_400, new string('i', 4096)), 172800.029491, 112.5, -337.5);

        // Every .NET version gives the same result for a tie in the seventh decimal place. .NET 11 rounds and converts
        // doubles differently, which would change the bytes of a document.
        var ties = document.RegisterFont(Edit(lato, bytes =>
        {
            Put16(bytes, Table(bytes, "head") + 18, 2048);
            Put16(bytes, Table(bytes, "hhea") + 4, 32);
        }));
        for (int tenths = 81; tenths < 200; tenths += 2)
        {
            decimal expected = decimal.Round(32m * tenths / 10 / 2048, 6, MidpointRounding.ToEven);
            Check((decimal)Math.Round(document.MeasureText(ties, tenths / 10.0, "").Ascent * 1e6) / 1_000_000 == expected,
                $"Ascent at {tenths / 10m} points.");
        }
        var drawing = new PdfDocumentBuilder();
        drawing.AddPage(100, 100).DrawText(drawing.RegisterFont(lato), 2.675, "A", 10, 10);
        using var drawn = PdfDocument.Open(drawing.Finish());
        Check(drawn.ReadPageEvidence().Single().Glyphs.Single().PointSize == 2.68, "A glyph's size must round alike.");
        foreach (var (value, digits, expected) in new[]
                 {
                     (310.0864505, 6, 310.08645), (-310.0864505, 6, -310.08645), (785.5670945, 6, 785.567094),
                     (181.9671875, 6, 181.967188), (2.675, 2, 2.68), (12.345, 2, 12.34), (1e300, 6, 1e300),
                 })
            Check(PdfRounding.Round(value, digits).Equals(expected), $"{value:R} rounded to {digits} places.");
    }

    private static void CheckRegistrationErrors(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        void Malformed(byte[] bytes, string? structure = null)
        {
            var error = Expect<ArgumentException>(() => document.RegisterFont(bytes));
            Check(error.ParamName == "fontBytes" &&
                (structure is null || error.Message.Contains(structure, StringComparison.OrdinalIgnoreCase)),
                $"Unexpected malformed font diagnostic: {error.Message}");
        }
        void Unsupported(byte[] bytes) => PdfError(() => document.RegisterFont(bytes), PdfErrorCode.UnsupportedFeature);

        Malformed([]);
        Malformed(lato[..20]);
        foreach (var (tag, headerSize) in new[] { ("name", 6), ("post", 32) })
        {
            Malformed(Edit(lato, bytes => "TEST"u8.CopyTo(bytes.AsSpan(DirectoryEntry(bytes, tag)))), tag);
            Malformed(Edit(lato, bytes => Put32(bytes, DirectoryEntry(bytes, tag) + 12, (uint)headerSize - 1)), tag);
        }
        Malformed(Edit(lato, bytes => Put16(bytes, Table(bytes, "name") + 4, 6)), "name");
        // Lato's format 3 post ends at the common header. Format 2 also needs a glyph name directory.
        Malformed(Edit(lato, bytes => Put32(bytes, Table(bytes, "post"), 0x00020000)), "post");
        byte[] bad = (byte[])lato.Clone();
        Put32(bad, DirectoryEntry(bad, "hmtx") + 8, uint.MaxValue - 1);
        Malformed(bad);
        bad = (byte[])lato.Clone();
        Put32(bad, DirectoryEntry(bad, "head") + 12, uint.MaxValue);
        Malformed(bad);
        Malformed(Edit(lato, bytes => Put16(bytes, Table(bytes, "head") + 18, 0)));
        Malformed(Edit(lato, bytes => Put16(bytes, Table(bytes, "hhea") + 34, 0)));
        Malformed(Edit(lato, bytes => Put32(bytes, DirectoryEntry(bytes, "hmtx") + 12, 4)));
        Malformed(Edit(lato, bytes => Put32(bytes, Table(bytes, "loca") + 4, uint.MaxValue)));
        int glyf = Table(lato, "glyf");
        // Glyph zero is a four-contour simple glyph. The instruction length follows the four endpoints.
        Malformed(Edit(lato, bytes => Put16(bytes, glyf + 10 + 2 * 4, ushort.MaxValue)), "glyf");
        // Lcaron (glyph 23) is composite. Its first component ID follows the header and flags.
        const int lcaron = 23;
        int componentId = glyf + (int)U32(lato, Table(lato, "loca") + 4 * lcaron) + 12;
        Malformed(Edit(lato, bytes => Put16(bytes, componentId, ushort.MaxValue)), "glyf");
        Malformed(Edit(lato, bytes => Put16(bytes, componentId, lcaron)), "glyf");
        Malformed(Edit(lato, bytes => Put32(bytes, Table(bytes, "cmap") + 8, uint.MaxValue)));
        byte[] shortMap = Map12(('A', 'A', 3));
        Put32(shortMap, 12, uint.MaxValue);
        Malformed(WithCmap(lato, (3, 10, shortMap)));
        Malformed(WithCmap(lato, (3, 10, Map12(('A', 'B', 3022))))); // group ends beyond maxp.numGlyphs
        Malformed(WithCmap(lato, (3, 10, Map12(('A', 'C', 2), ('B', 'D', 3)))));
        Malformed(WithCmap(lato, (3, 1, Map4('A', 3023))));
        byte[] badOffset = Map4('A', 98, indirect: true);
        Put16(badOffset, 28, 0xfffe);
        Malformed(WithCmap(lato, (3, 1, badOffset)));

        foreach (string signature in new[] { "ttcf", "OTTO", "wOFF", "wOF2" })
        {
            bad = (byte[])lato.Clone();
            Encoding.ASCII.GetBytes(signature).CopyTo(bad, 0);
            Unsupported(bad);
        }
        Unsupported(Edit(lato, bytes => "fvar"u8.CopyTo(bytes.AsSpan(DirectoryEntry(bytes, "fpgm")))));
        Unsupported(WithCmap(lato, (1, 0, Map4('A', 3))));
        foreach (int fsType in new[] { 0x0002, 0x0200 })
            Unsupported(Edit(lato, bytes => Put16(bytes, Table(bytes, "OS/2") + 8, fsType)));
        Malformed(Edit(lato, bytes => Put16(bytes, Table(bytes, "OS/2") + 8, 1)), "fsType");
        Malformed(Edit(lato, bytes => Put16(bytes, Table(bytes, "OS/2") + 8, 0x0006)), "fsType");
        var legacy = document.RegisterFont(Edit(lato, bytes =>
        {
            int os2 = Table(bytes, "OS/2");
            Put16(bytes, os2, 1);
            Put16(bytes, os2 + 8, 0x0206); // Legacy grants combine, and readers ignore bit 9.
        }));
        Metrics(document.MeasureText(legacy, 12, "Wi"), 15.306, 11.844, -2.556);
        foreach (int fsType in new[] { 0x0004, 0x0008, 0x0100 })
        {
            var font = document.RegisterFont(Edit(lato, bytes => Put16(bytes, Table(bytes, "OS/2") + 8, fsType)));
            Metrics(document.MeasureText(font, 12, "Wi"), 15.306, 11.844, -2.556);
        }
    }

    private static void CheckBitmapFonts(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        byte[] mixed = WithBitmapStrike(lato);
        Metrics(document.MeasureText(document.RegisterFont(mixed), 12, "A"), 8.124, 11.844, -2.556);

        // Both absent glyph records and a zero-contour glyph header leave the bitmaps as the only marks.
        foreach (int glyphLength in new[] { 0, 10 })
        {
            byte[] bitmapOnly = Edit(mixed, bytes =>
            {
                int glyphCount = U16(bytes, Table(bytes, "maxp") + 4);
                int loca = Table(bytes, "loca");
                for (int i = 1; i <= glyphCount; i++) Put32(bytes, loca + i * 4, (uint)glyphLength);
                int glyf = Table(bytes, "glyf");
                Array.Clear(bytes, glyf, glyphLength);
                Put32(bytes, DirectoryEntry(bytes, "glyf") + 12, (uint)glyphLength);
            });
            PdfError(() => document.RegisterFont(bitmapOnly), PdfErrorCode.UnsupportedFeature);
        }
    }

    private static void CheckLimits(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(lato);
        string full = new string('i', 4096);
        Metrics(document.MeasureText(font, 12, full), 11796.48, 11.844, -2.556);
        TextError(() => document.MeasureText(font, 12, full[..4095] + "\ud800"), PdfTextError.MalformedUtf16, 4095, 0xd800);
        PdfError(() => document.MeasureText(font, 12, full + "i"), PdfErrorCode.LimitExceeded);
        PdfError(() => document.MeasureText(font, 12, full + "\ud800"), PdfErrorCode.LimitExceeded);
        for (int i = 1; i < 8; i++) document.RegisterFont(lato);
        PdfError(() => document.RegisterFont(lato), PdfErrorCode.LimitExceeded);

        const int maxFontBytes = 8 * 1024 * 1024;
        var byteLimited = new PdfDocumentBuilder();
        byte[] padded = new byte[maxFontBytes + 1];
        // Exercise the serialized output cap separately from the registration budget.
        byte[] fullOnly = Edit(lato, data => Put16(data, Table(data, "OS/2") + 8, 0x0100));
        fullOnly.CopyTo(padded, 0);
        PdfError(() => byteLimited.RegisterFont(padded), PdfErrorCode.LimitExceeded);
        var page = byteLimited.AddPage(100, 100);
        for (int i = 0; i < 3; i++)
            page.DrawText(byteLimited.RegisterFont(padded.AsSpan(0, maxFontBytes)), 10, "A", 0, i);
        page.DrawText(byteLimited.RegisterFont(padded.AsSpan(0, maxFontBytes - lato.Length)), 10, "A", 0, 3);
        PdfError(() => byteLimited.RegisterFont(padded.AsSpan(0, lato.Length + 1)), PdfErrorCode.LimitExceeded);
        page.DrawText(byteLimited.RegisterFont(fullOnly), 10, "A", 0, 4); // 32 MiB of font programs exactly.
        PdfError(() => byteLimited.RegisterFont(lato), PdfErrorCode.LimitExceeded);
        Check(byteLimited.Finish().Length < 32 << 20, "Compressible fonts must fit the serialized byte budget.");

        // Use high-entropy padding on a small face to force raw streams. The programs alone
        // now fill the entire output budget and the PDF overhead must still cause a refusal.
        byte[] small = font.Font.PageProgram(['A']).Program.ToArray();
        Edit(small, data => Put16(data, Table(data, "OS/2") + 8, 0x0100)).CopyTo(padded, 0);
        new Random(43).NextBytes(padded.AsSpan(small.Length));
        var oversized = new PdfDocumentBuilder();
        var drawing = oversized.AddPage(100, 100);
        for (int i = 0; i < 4; i++)
            drawing.DrawText(oversized.RegisterFont(padded.AsSpan(0, maxFontBytes)), 10, "A", 0, i);
        PdfError(() => oversized.Finish(), PdfErrorCode.LimitExceeded);
    }

    private static void Metrics(PdfTextMetrics actual, double advance, double ascent, double descent) =>
        Check(actual.Advance == advance && actual.Ascent == ascent && actual.Descent == descent,
            $"Expected ({advance}, {ascent}, {descent}) pt; got ({actual.Advance}, {actual.Ascent}, {actual.Descent}).");

    private static void TextError(Action action, PdfTextError reason, int index, int value)
    {
        var error = Expect<PdfTextException>(action);
        Check(error.ParamName == "text" && error.Reason == reason && error.Utf16Index == index && error.Value == value &&
            error.Message.Contains($"index {index}", StringComparison.OrdinalIgnoreCase) &&
            error.Message.Contains(value.ToString("X"), StringComparison.OrdinalIgnoreCase),
            $"Expected {reason} at {index} for U+{value:X4}; got {error.Message}");
    }

    private static void PdfError(Action action, PdfErrorCode code) =>
        Check(Expect<PdfException>(action).Code == code, $"Expected {code}.");

    private static T Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T exception) { return exception; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidDataException(reason);
    }
}
