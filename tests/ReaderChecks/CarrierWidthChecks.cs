using System.Text;
using Blattkern;
using static TestFontFile;

// The supplied face is Lato Regular under a synthetic name, with plain WinAnsi. Only the carrier's
// widths disagree. Advances per 1,000: space 256, ( and ) 267, A 677, B 646.5, C 668, \ 452, é 528.
internal static class CarrierWidthChecks
{
    private const PdfCarrierRepairs Correct = PdfCarrierRepairs.EmbedTrueTypeFonts | PdfCarrierRepairs.CorrectTrueTypeWidths;
    private static readonly Dictionary<string, double> Advances = new() { ["("] = 267, ["A"] = 677, ["C"] = 668 };

    // The carrier declares ( as 280, A as 693 and C as 650.125. Every other used code agrees.
    private static readonly string Wrong = Face("Sample-Regular", (32, "256"), (40, "280"), (41, "267"), (65, "693"),
        (66, "646.5"), (67, "650.125"), (92, "452"), (233, "528"));
    private static readonly string Right = Face("Sample-Regular", (65, "677"), (66, "646.5"));
    // A page that shows A without ( or C corrects A alone. Codes 42 to 64 lie between them.
    private static readonly string OnlyA = $" 280 267 {string.Join(' ', Enumerable.Repeat("0", 23))} 677 646.5 650.125 ";
    // The random documents use these two as well. Exact agrees on every code. Other disagrees on ), A, B and é.
    private static readonly string Exact = Face("Sample-Regular", (32, "256"), (40, "267"), (41, "267"), (65, "677"),
        (66, "646.5"), (67, "668"), (92, "452"), (233, "528"));
    private static readonly string Other = Face("Sample-Regular", (32, "256"), (40, "267"), (41, "261.5"), (65, "677.75"),
        (66, "600"), (67, "668"), (92, "452"), (233, "500.25"));

    internal static void Run(string fixtures)
    {
        byte[] sample = CarrierFontChecks.WithNames(File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf")),
            (1, "Sample"), (2, "Regular"), (6, "Sample-Regular"));
        var embed = new PdfCarrierRepairOptions { Repairs = PdfCarrierRepairs.EmbedTrueTypeFonts, FontResolver = _ => sample };
        var options = embed with { Repairs = Correct };

        // Without permission the mismatch still refuses the font and leaves the carrier unchanged.
        byte[] simple = CarrierFontChecks.Carrier(Wrong, "BT 10 80 Td /F 12 Tf (AABA) Tj ET");
        Refuse(simple, embed, PdfFontEmbeddingStatus.IncompatibleMetrics);
        using (var pdf = PdfDocument.Open(simple))
        {
            try
            {
                pdf.RepairPdfA3Carrier(new() { Repairs = PdfCarrierRepairs.CorrectTrueTypeWidths, FontResolver = _ => sample });
                throw new InvalidDataException("Width correction ran without the embedding repair.");
            }
            catch (ArgumentException error) when (error is not ArgumentOutOfRangeException) { }
        }

        // Repeated glyphs. B keeps its width, so it stays in the string that follows.
        Rewrite(options, "BT 10 80 Td /F 12 Tf (AABA) Tj ET", "BT 10 80 Td /F 12 Tf [(A) -16 (A) -16 (BA) -16] TJ ET");
        // Existing adjustments keep their tokens. C is wider in the supplied face than declared.
        Rewrite(options, "BT 10 80 Td /F 12 Tf [(A) 120 (BA) -30.5 (C)] TJ ET",
            "BT 10 80 Td /F 12 Tf [(A) -16 120 (BA) -16 -30.5 (C) 17.875] TJ ET", " 677 646.5 668 ");
        // Successive operations, a hexadecimal string, escapes and a code above 126.
        Rewrite(options, "BT 10 80 Td /F 12 Tf <4142>Tj(\\(A\\)\\\\)Tj <41E9> Tj ET",
            "BT 10 80 Td /F 12 Tf [(A) -16 (B)] TJ[(\\() -13 (A) -16 (\\)\\\\)] TJ [(A) -16 (\\351)] TJ ET", " 267 267 ");
        // The two operators that move to the next line, without a space before the operand.
        Rewrite(options, "BT 10 80 Td /F 12 Tf 14 TL(A)' 2 1(A B)\" ET",
            "BT 10 80 Td /F 12 Tf 14 TL T* [(A) -16] TJ 2 Tw 1 Tc T* [(A) -16 ( B)] TJ ET");
        // Spacing, scaling and rise apply to the adjustment as they do to the width it replaces.
        Rewrite(options, "BT 1 0 0 1 10 80 Tm /F 9 Tf 3 Tc 5 Tw 80 Tz 2 Ts (A A) Tj (B) Tj ET",
            "BT 1 0 0 1 10 80 Tm /F 9 Tf 3 Tc 5 Tw 80 Tz 2 Ts [(A) -16 ( A) -16] TJ (B) Tj ET");
        // Invisible text is repositioned too. The font is embedded for its visible use.
        Rewrite(options, "BT 10 80 Td /F 12 Tf (B) Tj 3 Tr (A) Tj 0 Tr (B) Tj ET",
            "BT 10 80 Td /F 12 Tf (B) Tj 3 Tr [(A) -16] TJ 0 Tr (B) Tj ET");
        // Text that is invisible on its first use is repositioned as well.
        Rewrite(options, "BT 10 80 Td /F 12 Tf 3 Tr (A) Tj 0 Tr (AB) Tj ET",
            "BT 10 80 Td /F 12 Tf 3 Tr [(A) -16] TJ 0 Tr [(A) -16 (B)] TJ ET");
        // Operations that show no glyph keep their bytes.
        Rewrite(options, "BT 10 80 Td /F 12 Tf () Tj [] TJ [5 ()] TJ (A) Tj ET",
            "BT 10 80 Td /F 12 Tf () Tj [] TJ [5 ()] TJ [(A) -16] TJ ET");
        // An operation without corrected codes keeps its bytes, and so does a comment elsewhere.
        Rewrite(options, "BT 10 80 Td /F 12 Tf (B) Tj % (A) Tj\n[(B)] TJ (A) % note\n Tj ET",
            "BT 10 80 Td /F 12 Tf (B) Tj % (A) Tj\n[(B)] TJ [(A) -16] TJ ET");

        CheckOtherFont(options);
        CheckFractions(sample, options);
        CheckAlias(sample, options);
        CheckPageStreams(options);
        CheckOtherContent(options);
        CheckForms(options);
        CheckLongRun(options);
        CheckRandomContent(options);
        CheckRefusals(sample, options);
        CheckUnresolvedNames(options);
        CheckGlyphProcedures(options);
        CheckParserLimit(sample);
    }

    private static string Face(string name, params (int Code, string Width)[] declared)
    {
        string[] widths = Enumerable.Repeat("0", 233 - 32 + 1).ToArray();
        foreach (var (code, width) in declared) widths[code - 32] = width;
        return $"<< /Type /Font /Subtype /TrueType /BaseFont /{name} /FirstChar 32 /LastChar 233 " +
            $"/Widths [{string.Join(' ', widths)}] /Encoding /WinAnsiEncoding >>";
    }

    private static byte[] TwoFonts(string content, params string[] extra) => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R /G 6 0 R >> /XObject << /X 7 0 R >> >> /Contents 4 0 R >>",
        TestPdfFile.Stream(content), Wrong, Right, .. extra
    ], version: "1.7");

    private static string Form(string content) => TestPdfFile.Stream(content).Replace("<< /Length",
        "<< /Type /XObject /Subtype /Form /BBox [0 0 200 100] /Length");

    private static ReadOnlySpan<byte> Revision(PdfCarrierRepairResult result, byte[] original) => result.Pdf.Span[original.Length..];

    private static bool Contains(ReadOnlySpan<byte> bytes, string text) => bytes.IndexOf(Encoding.Latin1.GetBytes(text)) >= 0;

    private static PdfCarrierRepairResult Repair(byte[] original, PdfCarrierRepairOptions options, string description)
    {
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(options);
        if (!result.Pdf.Span.StartsWith(original) || !result.Pdf.Span.SequenceEqual(pdf.RepairPdfA3Carrier(options).Pdf.Span))
            throw new InvalidDataException($"The width correction lost the original prefix or was not deterministic: {description}.");
        if (result.Inspection.Findings.Count != 0)
            throw new InvalidDataException($"Width correction left findings: {description}: {string.Join(", ", result.Inspection.Findings)} {string.Join(", ", result.Fonts)}");
        using var repaired = PdfDocument.Open(result.Pdf);
        var before = pdf.ReadPageEvidence();
        var after = repaired.ReadPageEvidence();
        if (before.Count != after.Count || !repaired.RepairPdfA3Carrier(options).Pdf.Span.SequenceEqual(result.Pdf.Span))
            throw new InvalidDataException($"The corrected carrier changed its pages or was repaired again: {description}.");
        for (int page = 0; page < before.Count; page++)
            ComparePositions(before[page], after[page], description);
        return result;
    }

    // Each glyph keeps its origin. The end of a corrected glyph follows the supplied advance.
    private static void ComparePositions(PdfPageEvidence before, PdfPageEvidence after, string description)
    {
        const double tolerance = 1e-9;
        if (before.Error is not null || after.Error is not null || before.Glyphs.Count != after.Glyphs.Count)
            throw new InvalidDataException($"Page {before.Number} lost glyph evidence: {description}.");
        for (int i = 0; i < before.Glyphs.Count; i++)
        {
            var (old, updated) = (before.Glyphs[i], after.Glyphs[i]);
            bool same = old.Unicode == updated.Unicode && old.PointSize == updated.PointSize && old.Sequence == updated.Sequence &&
                old.RenderingMode == updated.RenderingMode && old.Orientation == updated.Orientation &&
                Math.Abs(old.Start.X - updated.Start.X) < tolerance && Math.Abs(old.Start.Y - updated.Start.Y) < tolerance;
            if (!same) throw new InvalidDataException($"Glyph {i} ({old.Unicode}) moved from {old.Start} to {updated.Start}: {description}.");
        }
    }

    private static void Rewrite(PdfCarrierRepairOptions options, string content, string expected, string? widths = null)
    {
        widths ??= OnlyA;
        byte[] original = CarrierFontChecks.Carrier(Wrong, content);
        var result = Repair(original, options, content);
        if (result.Fonts is not [{ BaseFont: "Sample-Regular", ObjectNumber: 5, Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] }] ||
            !result.AppliedRepairs.SequenceEqual([new(PdfCarrierRepairs.EmbedTrueTypeFonts, 5, 0, 1),
                new(PdfCarrierRepairs.CorrectTrueTypeWidths, 5, 0, 1), new(PdfCarrierRepairs.CorrectTrueTypeWidths, 4, 0, 1)]))
            throw new InvalidDataException($"Unexpected width correction report for {content}: {string.Join(", ", result.AppliedRepairs)}");
        var revision = Revision(result, original);
        // Only the mismatched codes that the page uses change.
        if (!Contains(revision, $"stream\n{expected}\nendstream") || !Contains(revision, widths))
            throw new InvalidDataException($"Expected the content {expected} and the widths {widths}.");

        // The end of each glyph reports the supplied advance, scaled like the width it replaces.
        using var repaired = PdfDocument.Open(result.Pdf);
        bool scaled = content.Contains("Tz", StringComparison.Ordinal);
        double size = content.Contains("/F 9 Tf", StringComparison.Ordinal) ? 9 : 12;
        foreach (var glyph in repaired.ReadPageEvidence().Single().Glyphs)
            if (Advances.TryGetValue(glyph.Unicode, out double advance) &&
                Math.Abs(glyph.End.X - glyph.Start.X - advance * size / 1000 * (scaled ? 0.8 : 1)) > 1e-9)
                throw new InvalidDataException($"The glyph {glyph.Unicode} does not report the supplied advance in {content}.");
    }

    // G follows the corrected run without setting a position, so it depends on the adjustment after the last A.
    private static void CheckOtherFont(PdfCarrierRepairOptions options)
    {
        byte[] original = TwoFonts("BT 10 80 Td /F 12 Tf (BA) Tj /G 12 Tf (AB) Tj /F 12 Tf (C) Tj ET", Form(""));
        var result = Repair(original, options, "another font after a corrected run");
        if (result.Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] },
                { ObjectNumber: 6, Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [] }] ||
            result.AppliedRepairs.Count(repair => repair.Kind == PdfCarrierRepairs.CorrectTrueTypeWidths) != 2 ||
            !Contains(Revision(result, original), "/F 12 Tf [(BA) -16] TJ /G 12 Tf (AB) Tj /F 12 Tf [(C) 17.875] TJ ET"))
            throw new InvalidDataException("A font with matching widths was changed or lost its position.");
    }

    // With 2,048 units per em the advance of A is 661.1328125. Six decimals leave 661.132812.
    private static void CheckFractions(byte[] sample, PdfCarrierRepairOptions options)
    {
        byte[] fine = Edit(sample, font => Put16(font, Table(font, "head") + 18, 2048));
        string face = Face("Sample-Regular", (65, "693.25"), (66, "631.3"));
        byte[] original = CarrierFontChecks.Carrier(face, "BT 10 80 Td /F 12 Tf (ABA) Tj ET");
        var result = Repair(original, options with { FontResolver = _ => fine }, "fractional advances");
        var revision = Revision(result, original);
        if (result.Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] }] ||
            !Contains(revision, "[(A) -32.117188 (BA) -32.117188] TJ") || !Contains(revision, " 661.132812 631.3 "))
            throw new InvalidDataException("Expected the advance rounded to six decimals and its exact difference.");
    }

    // The family alias is renamed as before, and the widths are corrected in the same font dictionary.
    private static void CheckAlias(byte[] sample, PdfCarrierRepairOptions options)
    {
        string alias = Wrong.Replace("/BaseFont /Sample-Regular", "/BaseFont /Sample");
        byte[] original = CarrierFontChecks.Carrier(alias, "BT 10 80 Td /F 12 Tf (AB) Tj ET");
        var result = Repair(original, options, "a family alias");
        var revision = Revision(result, original);
        if (result.Fonts is not [{ BaseFont: "Sample", Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] }] ||
            !Contains(revision, "/BaseFont /Sample-Regular ") || !Contains(revision, " 677 646.5 650.125 ") ||
            !Contains(revision, "[(A) -16 (B)] TJ"))
            throw new InvalidDataException("An alias with mismatched widths was not corrected.");

        // A width mismatch must not hide a glyph the supplied face lacks.
        byte[] missing = WithCmap(sample, (3, 1, Map4('A', 3)));
        Refuse(original, options with { FontResolver = _ => missing }, PdfFontEmbeddingStatus.IncompatibleMapping);
    }

    private static void CheckPageStreams(PdfCarrierRepairOptions options)
    {
        const string catalog = "<< /Type /Catalog /Pages 2 0 R >>";
        static string Page(string contents) =>
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R >> >> /Contents {contents} >>";

        // The text object continues in the second stream. Each stream is replaced under its own number.
        byte[] original = TestPdfFile.Build([catalog, "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page("[4 0 R 6 0 R 7 0 R]"),
            TestPdfFile.Stream("BT 10 80 Td /F 12 Tf (A) Tj"), Wrong, TestPdfFile.Stream("(B) Tj"),
            TestPdfFile.Stream("(CA) Tj ET")], version: "1.7");
        var result = Repair(original, options, "a page with three content streams");
        var revision = Revision(result, original);
        if (!result.AppliedRepairs.Where(repair => repair.Kind == PdfCarrierRepairs.CorrectTrueTypeWidths)
                .Select(repair => repair.ObjectNumber).SequenceEqual([5, 4, 7]) ||
            !Contains(revision, "stream\nBT 10 80 Td /F 12 Tf [(A) -16] TJ\nendstream") ||
            !Contains(revision, "stream\n[(C) 17.875 (A) -16] TJ ET\nendstream") || Contains(revision, "6 0 obj"))
            throw new InvalidDataException("Expected in-place replacements of the first and last page streams.");

        // Two pages share one stream and one font. The report names both pages.
        original = TestPdfFile.Build([catalog, "<< /Type /Pages /Count 2 /Kids [3 0 R 6 0 R] >>", Page("4 0 R"),
            TestPdfFile.Stream("BT 10 80 Td /F 12 Tf (A) Tj ET"), Wrong, Page("[4 0 R]")], version: "1.7");
        result = Repair(original, options, "a stream shared by two pages");
        if (result.Fonts is not [{ Page: 1, WidthCorrectedPages: [1, 2] }] ||
            !result.AppliedRepairs.Contains(new(PdfCarrierRepairs.CorrectTrueTypeWidths, 4, 0, 1)))
            throw new InvalidDataException("Expected both pages of the shared stream in the font report.");

        // Operands and their operator in different streams cannot be replaced in one object.
        Refuse(TestPdfFile.Build([catalog, "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page("[4 0 R 6 0 R]"),
            TestPdfFile.Stream("BT 10 80 Td /F 12 Tf (A)"), Wrong, TestPdfFile.Stream("Tj ET")], version: "1.7"),
            options, PdfFontEmbeddingStatus.UnsupportedWidthCorrection);
    }

    private static void CheckOtherContent(PdfCarrierRepairOptions options)
    {
        const string catalog = "<< /Type /Catalog /Pages 2 0 R >>", pages = "<< /Type /Pages /Count 1 /Kids [3 0 R] >>";

        // A compressed stream is decoded first. The short replacement is stored without a filter.
        using var packed = new MemoryStream();
        using (var deflate = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write("BT 10 80 Td /F 12 Tf (AB) Tj ET"u8);
        string compressed = TestPdfFile.Stream(Encoding.Latin1.GetString(packed.ToArray()))
            .Replace("<< /Length", "<< /Filter /FlateDecode /DecodeParms << /Predictor 1 >> /Length");
        byte[] original = TestPdfFile.Build([catalog, pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R >> >> /Contents 4 0 R >>",
            compressed, Wrong], version: "1.7");
        var result = Repair(original, options, "a compressed content stream");
        if (!Contains(Revision(result, original), "4 0 obj\n<< /Length 40 >>\nstream\nBT 10 80 Td /F 12 Tf [(A) -16 (B)] TJ ET\nendstream"))
            throw new InvalidDataException("Expected the decoded replacement without the original filter entries.");

        // A graphics state parameter selects the font. An annotation appearance and a tiling pattern
        // draw with it. Both keep the entries of their stream dictionaries.
        string appearance = TestPdfFile.Stream("BT /F 12 Tf (A) Tj ET").Replace("<< /Length",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 20 20] /Resources << /Font << /F 5 0 R >> >> /Length");
        original = TestPdfFile.Build([catalog, pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Annots [6 0 R] " +
                "/Resources << /ExtGState << /GS << /Type /ExtGState /Font [5 0 R 12] >> >> /Pattern << /P 8 0 R >> >> >>",
            TestPdfFile.Stream("BT 10 80 Td /GS gs (BA) Tj ET /Pattern cs /P scn 0 0 50 50 re f"), Wrong,
            "<< /Type /Annot /Subtype /Stamp /Rect [0 0 20 20] /F 4 /AP << /N 7 0 R >> >>", appearance,
            TestPdfFile.Stream("BT /F 3 Tf (CB) Tj ET").Replace("<< /Length", "<< /Type /Pattern /PatternType 1 /PaintType 1 " +
                "/TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << /Font << /F 5 0 R >> >> /Length")], version: "1.7");
        result = Repair(original, options, "a font from a graphics state, an annotation appearance and a pattern");
        var revision = Revision(result, original);
        if (result.Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] }] ||
            !Contains(revision, "BT 10 80 Td /GS gs [(BA) -16] TJ ET") ||
            !Contains(revision, "7 0 obj\n<< /BBox [0 0 20 20] /Length 27 /Resources << /Font << /F 5 0 R >> >> /Subtype /Form /Type /XObject >>\nstream\nBT /F 12 Tf [(A) -16] TJ ET\nendstream"))
            throw new InvalidDataException("Expected corrections in the page and in the annotation appearance.");
        if (!result.AppliedRepairs.Where(repair => repair.Kind == PdfCarrierRepairs.CorrectTrueTypeWidths)
                .Select(repair => repair.ObjectNumber).SequenceEqual([5, 4, 7, 8]) ||
            !Contains(revision, "/TilingType 1 /Type /Pattern /XStep 10 /YStep 10 >>\nstream\nBT /F 3 Tf [(C) 17.875 (B)] TJ ET\nendstream"))
            throw new InvalidDataException("Expected a correction in the tiling pattern.");
    }

    private static void CheckForms(PdfCarrierRepairOptions options)
    {
        // The form inherits the selected font. Drawn twice with the same font, its stream is replaced once.
        byte[] original = TwoFonts("BT /F 12 Tf ET 1 0 0 1 10 80 cm /X Do 1 0 0 1 0 -20 cm /X Do", Form("BT (ABA) Tj ET"));
        var result = Repair(original, options, "a form drawn twice with one font");
        if (result.Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] }] ||
            !result.AppliedRepairs.Contains(new(PdfCarrierRepairs.CorrectTrueTypeWidths, 7, 0, 1)) ||
            result.AppliedRepairs.Any(repair => repair.ObjectNumber == 4) ||
            !Contains(Revision(result, original), "BT [(A) -16 (BA) -16] TJ ET"))
            throw new InvalidDataException("Expected a single replacement of the shared form.");

        // Drawn with two fonts, the same bytes would need two different adjustments. Refuse the
        // mismatched font and leave its content alone. The other font is still embedded.
        original = TwoFonts("BT /F 12 Tf ET 1 0 0 1 10 80 cm /X Do BT /G 12 Tf ET 1 0 0 1 0 -20 cm /X Do", Form("BT (ABA) Tj ET"));
        using var pdf = PdfDocument.Open(original);
        result = pdf.RepairPdfA3Carrier(options);
        var revision = Revision(result, original);
        if (result.Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.UnsupportedWidthCorrection, WidthCorrectedPages: [] },
                { ObjectNumber: 6, Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [] }] ||
            result.AppliedRepairs is not [{ Kind: PdfCarrierRepairs.EmbedTrueTypeFonts, ObjectNumber: 6 }] ||
            !result.Pdf.Span.StartsWith(original) || Contains(revision, "5 0 obj") || Contains(revision, "7 0 obj") ||
            Contains(revision, " TJ") || !result.Inspection.Findings.Any(finding => finding.Kind == PdfA3FindingKind.FontNotEmbedded))
            throw new InvalidDataException($"A form drawn with two fonts was partly corrected: {string.Join(", ", result.Fonts)}.");
        using var partial = PdfDocument.Open(result.Pdf);
        if (!partial.ReadPageEvidence().Single().Glyphs.SequenceEqual(pdf.ReadPageEvidence().Single().Glyphs))
            throw new InvalidDataException("Refusing a width correction changed glyph evidence.");
    }

    // A run longer than an array may hold continues in a second TJ at the same text position.
    private static void CheckLongRun(PdfCarrierRepairOptions options)
    {
        byte[] original = CarrierFontChecks.Carrier(Wrong, $"BT 1 0 0 1 10 80 Tm /F 0.01 Tf ({new string('A', 5000)}) Tj (B) Tj ET");
        var result = Repair(original, options, "a run of 5,000 corrected glyphs");
        using var repaired = PdfDocument.Open(result.Pdf);
        var revision = Revision(result, original);
        // 4,095 glyphs with their adjustments and one more glyph fill the first array.
        string[] items = Enumerable.Range(0, 10000).Select(i => i % 2 == 0 ? "(A)" : "-16").ToArray();
        string expected = $"BT 1 0 0 1 10 80 Tm /F 0.01 Tf [{string.Join(' ', items[..8191])}] TJ [{string.Join(' ', items[8191..])}] TJ (B) Tj ET";
        const string header = "4 0 obj\n<< /Filter /FlateDecode /Length ";
        int start = revision.IndexOf(Encoding.Latin1.GetBytes(header));
        if (repaired.ReadPageEvidence().Single().Glyphs.Count != 5001 || result.AppliedRepairs.Count != 3 || start < 0)
            throw new InvalidDataException("Expected a compressed replacement for the long run.");
        var stream = revision[(start + header.Length)..];
        int digits = stream.IndexOf(" >>\nstream\n"u8);
        int length = int.Parse(Encoding.ASCII.GetString(stream[..digits]), System.Globalization.CultureInfo.InvariantCulture);
        using var inflated = new MemoryStream();
        using (var inflate = new System.IO.Compression.ZLibStream(new MemoryStream(stream.Slice(digits + 11, length).ToArray()),
            System.IO.Compression.CompressionMode.Decompress))
            inflate.CopyTo(inflated);
        if (length >= expected.Length || Encoding.Latin1.GetString(inflated.ToArray()) != expected)
            throw new InvalidDataException("Expected the long run in two arrays.");
    }

    // Fixed seeds build pages, forms and page stream arrays from the text operators. Forms inherit the
    // selected font or bring their own resources, so some documents must be refused. Whatever the
    // outcome, the page reader must find every glyph where it was.
    private static void CheckRandomContent(PdfCarrierRepairOptions options)
    {
        const string fonts = "/Font << /F 5 0 R /G 6 0 R /H 7 0 R >>", swapped = "/Font << /F 7 0 R /G 5 0 R /H 6 0 R >>";
        const string rest = "/XObject << /X1 8 0 R /X2 9 0 R >> /ExtGState << /GS << /Type /ExtGState /Font [5 0 R 11] >> >>";
        int corrected = 0, refused = 0;
        for (int seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            string Number() => random.Next(5) switch { 0 => "0", 1 => random.Next(-40, 200).ToString(), 2 => "-12.5", 3 => "7", _ => "1.25" };
            string Text()
            {
                const string codes = "ABC() \\\u00e9AAB";
                var bytes = Enumerable.Range(0, random.Next(1, 7)).Select(_ => (byte)codes[random.Next(codes.Length)]).ToArray();
                return random.Next(4) == 0 ? $"<{Convert.ToHexString(bytes)}>" : $"({string.Concat(bytes.Select(value =>
                    value is (byte)'(' or (byte)')' or (byte)'\\' ? $"\\{(char)value}" : value > 126 ? $"\\{Convert.ToString(value, 8)}" : $"{(char)value}"))})";
            }
            string Content(int depth, bool select)
            {
                var content = new StringBuilder(select ? "BT /F 12 Tf " : "");
                int saved = 0;
                for (int count = random.Next(3, 28); count > 0; count--)
                {
                    // An unmatched Q would refuse every correction.
                    int choice = random.Next(26);
                    if (choice == 1 && saved == 0) choice = 0;
                    saved += choice switch { 0 => 1, 1 => -1, _ => 0 };
                    content.Append(choice switch
                    {
                        0 => "q", 1 => "Q", 2 => "BT", 3 => "ET",
                        4 or 5 => $"/F {random.Next(1, 30)} Tf", 6 => $"/G {random.Next(1, 30)} Tf", 7 => $"/H {random.Next(1, 30)} Tf",
                        8 => $"{Number()} Tc", 9 => $"{Number()} Tw", 10 => $"{random.Next(50, 150)} Tz", 11 => $"{Number()} TL",
                        12 => $"{Number()} {Number()} Td", 13 => "T*", 14 => $"1 0 0 1 {Number()} {Number()} Tm",
                        15 or 16 or 17 => $"{Text()} Tj",
                        18 or 19 => $"[{string.Join(' ', Enumerable.Range(0, random.Next(6)).Select(_ => random.Next(3) == 0 ? Number() : Text()))}] TJ",
                        20 => $"{Text()} '", 21 => $"{Number()} {Number()} {Text()} \"", 22 => $"{random.Next(8)} Tr",
                        23 when depth < 2 => $"/X{depth + 1} Do", 24 => "/GS gs", _ => $"{Number()} Ts"
                    }).Append(random.Next(5) == 0 ? '\n' : ' ');
                }
                return content.ToString();
            }
            string Form(int depth)
            {
                string resources = random.Next(3) switch { 0 => "", 1 => $"/Resources << {fonts} {rest} >> ", _ => $"/Resources << {swapped} {rest} >> " };
                return TestPdfFile.Stream(Content(depth, random.Next(2) == 0)).Replace("<< /Length",
                    $"<< /Type /XObject /Subtype /Form /BBox [0 0 600 600] {resources}/Length");
            }
            string Page(string contents) => $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 600] /Resources << {fonts} {rest} >> /Contents {contents} >>";
            byte[] original = TestPdfFile.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 2 /Kids [3 0 R 11 0 R] >>",
                Page(random.Next(3) == 0 ? "[4 0 R 10 0 R]" : "4 0 R"), TestPdfFile.Stream(Content(0, true)), Wrong, Exact, Other,
                Form(1), Form(2), TestPdfFile.Stream(Content(0, random.Next(2) == 0)), Page(random.Next(2) == 0 ? "4 0 R" : "12 0 R"),
                TestPdfFile.Stream(Content(0, true))], version: "1.7");
            using var pdf = PdfDocument.Open(original);
            var result = pdf.RepairPdfA3Carrier(options);
            using var repaired = PdfDocument.Open(result.Pdf);
            var (before, after) = (pdf.ReadPageEvidence(), repaired.ReadPageEvidence());
            for (int page = 0; page < before.Count; page++)
                ComparePositions(before[page], after[page], $"random content {seed}");
            if (!result.Pdf.Span.StartsWith(original)) throw new InvalidDataException($"Random content {seed} lost its original bytes.");
            if (result.Fonts.Any(font => font.WidthCorrectedPages.Count > 0)) corrected++;
            if (result.Fonts.Any(font => font.Status == PdfFontEmbeddingStatus.UnsupportedWidthCorrection)) refused++;
        }
        if (corrected < 200 || refused < 10)
            throw new InvalidDataException($"Random content exercised {corrected} corrections and {refused} refusals.");
    }

    private static void CheckRefusals(byte[] sample, PdfCarrierRepairOptions options)
    {
        const string text = "BT 10 80 Td /F 12 Tf (A) Tj ET";
        var refused = PdfFontEmbeddingStatus.UnsupportedWidthCorrection;

        // Operands the walk reads as text but cannot rewrite one for one.
        foreach (string content in new[] { "BT /F 12 Tf 1 (A) Tj ET", "BT /F 12 Tf [(A) /name] TJ ET", "BT /F 12 Tf (x) 1 (A) \" ET",
            "BT /F 12 Tf [(A)] 1 (A) ' ET", "BT /F 12 Tf (A) Tj (A) 1 Tj ET",
            // Readers disagree on the font after an unmatched Q or a font operator with other operands.
            "BT /F 12 Tf (A) Tj ET Q BT (A) Tj ET", "BT /F 12 Tf (A) Tj /F Tf (A) Tj ET" })
            Refuse(CarrierFontChecks.Carrier(Wrong, content), options, refused);
        // A reader that takes the last operands selects G and draws the form.
        Refuse(TwoFonts("BT /F 12 Tf (A) Tj 5 /G 12 Tf (A) Tj ET", Form("")), options, refused);
        Refuse(TwoFonts("BT /F 12 Tf (A) Tj ET /X 1 Do", Form("BT /F 12 Tf (A) Tj ET")), options, refused);
        // Without a subtype this walk does not enter the stream.
        Refuse(TwoFonts("BT /F 12 Tf (A) Tj ET /X Do", TestPdfFile.Stream("BT /F 12 Tf (A) Tj ET")), options, refused);

        // Content that inspection skips could draw with the corrected font. LZW is forbidden in PDF/A.
        string lzw = TestPdfFile.Stream("\u0080\u0010\u0010").Replace("<< /Length", "<< /Filter /LZWDecode /Length");
        Refuse(TestPdfFile.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R >> >> /Contents [4 0 R 6 0 R] >>",
            TestPdfFile.Stream(text), Wrong, lzw], version: "1.7"), options, refused);

        // An appearance for a pressed widget is outside the normal appearance that inspection follows.
        const string annotated = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R >> >> /Contents 4 0 R /Annots [6 0 R] >>";
        Refuse(TestPdfFile.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", annotated,
            TestPdfFile.Stream(text), Wrong, "<< /Type /Annot /Subtype /Stamp /Rect [0 0 10 10] /F 4 /AP << /N 7 0 R /D 7 0 R >> >>",
            Form("")], version: "1.7"), options, refused);

        // A Type 3 glyph procedure is interpreted once, whichever page draws the glyph.
        const string resources = "/Resources << /Font << /F 5 0 R /T 6 0 R >> >>";
        Refuse(TestPdfFile.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] {resources} /Contents 4 0 R >>",
            TestPdfFile.Stream("BT 10 80 Td /F 12 Tf (B) Tj /T 12 Tf (a) Tj ET"), Wrong,
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 7 0 R >> " +
                $"/Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000] {resources} >>",
            TestPdfFile.Stream("1000 0 d0 BT /F 500 Tf (A) Tj ET")], version: "1.7"), options, refused);

        // A stream that declares another role keeps its bytes.
        Refuse(TestPdfFile.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream(text).Replace("<< /Length", "<< /Type /EmbeddedFile /Length"), Wrong], version: "1.7"), options, refused);

        // The adjustment is exact only for a declared width with a bounded number of digits.
        foreach (string width in new[] { new string('9', 40) + ".5", "-79228162514264337593543950335.0", "1000000000", "693.0000000000000000001" })
            Refuse(CarrierFontChecks.Carrier(Wrong.Replace(" 693 ", $" {width} "), text), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
    }

    // Some readers look a missing name up in the resources of the enclosing page, or keep the previous font.
    private static void CheckUnresolvedNames(PdfCarrierRepairOptions options)
    {
        const string text = "BT 10 80 Td /F 12 Tf (A) Tj ET";
        string bare = Form("BT /F 12 Tf (AB) Tj ET").Replace("/Length", "/Resources << /Font << >> >> /Length");
        Refuse(TwoFonts($"{text} /X Do", bare), options, PdfFontEmbeddingStatus.UnsupportedWidthCorrection);
        foreach (string content in new[] { $"{text} /Missing Do", $"/Missing gs {text}", $"/Pattern cs /Missing scn {text}",
            $"BT (A) Tj ET {text}", $"{text} BT /Missing 12 Tf [(A)] TJ ET" })
            Refuse(CarrierFontChecks.Carrier(Wrong, content), options, PdfFontEmbeddingStatus.UnsupportedWidthCorrection);

        // A missing name that no text uses cannot change what a reader draws. The page reader rejects it.
        using var unused = PdfDocument.Open(CarrierFontChecks.Carrier(Wrong, $"/Missing 12 Tf {text}"));
        if (unused.RepairPdfA3Carrier(options).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] }])
            throw new InvalidDataException("An unused font name prevented a width correction.");
    }

    // Without its own resources a Type 3 font looks names up on the page that shows the glyph.
    private static void CheckGlyphProcedures(PdfCarrierRepairOptions options)
    {
        static byte[] Document(string procedure, string firstFont) => TestPdfFile.Build(["<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R 8 0 R] >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F {firstFont} /T 6 0 R >> >> /Contents 9 0 R >>",
            TestPdfFile.Stream("BT 10 80 Td /T 12 Tf (a) Tj /F 12 Tf (AB) Tj ET"), Wrong,
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 7 0 R >> " +
                "/Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000] >>",
            TestPdfFile.Stream(procedure),
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R /T 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT 10 80 Td /T 12 Tf (a) Tj ET")], version: "1.7");

        // The first page selects another font under the name that draws with font 5 on the second page.
        Refuse(Document("1000 0 d0 BT /F 500 Tf (AB) Tj ET", Right), options, PdfFontEmbeddingStatus.UnsupportedWidthCorrection);

        // A procedure that names no resource draws the same on every page.
        var original = Document("1000 0 0 0 750 750 d1 0 0 750 750 re f", "5 0 R");
        var result = Repair(original, options, "a Type 3 font without resources");
        if (result.Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [2] }] ||
            !Contains(Revision(result, original), "/T 12 Tf (a) Tj /F 12 Tf [(A) -16 (B)] TJ ET"))
            throw new InvalidDataException("Expected a correction beside a Type 3 font without resources.");
    }

    // Two parsed values for each corrected glyph can exceed the limit that the original stays within.
    private static void CheckParserLimit(byte[] sample)
    {
        byte[] original = TestPdfFile.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R /G 6 0 R >> >> /Contents 4 0 R /Annots [7 0 R] >>",
            TestPdfFile.Stream($"BT 10 80 Td /F 0.1 Tf ({new string('A', 2000)}) Tj /G 12 Tf (AB) Tj ET"), Wrong, Right,
            "<< /Type /Annot /Subtype /Link /Rect [0 0 20 20] /F 0 >>"], version: "1.7");
        int calls = 0;
        var options = new PdfCarrierRepairOptions
        {
            Repairs = Correct | PdfCarrierRepairs.AnnotationPrintFlag,
            FontResolver = _ => { calls++; return sample; }
        };
        var limits = new PdfOpenOptions { MaximumParsedValues = 3000 };
        using var pdf = PdfDocument.Open(original, options: limits);
        var result = pdf.RepairPdfA3Carrier(options);
        // The refusal leaves the text alone and keeps the other font and the other repair.
        if (result.Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.UnsupportedWidthCorrection, WidthCorrectedPages: [] },
                { ObjectNumber: 6, Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [] }] || calls != 1 ||
            result.AppliedRepairs is not [{ Kind: PdfCarrierRepairs.AnnotationPrintFlag, ObjectNumber: 7 },
                { Kind: PdfCarrierRepairs.EmbedTrueTypeFonts, ObjectNumber: 6 }] ||
            !result.Pdf.Span.StartsWith(original) || Contains(Revision(result, original), " TJ"))
            throw new InvalidDataException($"Expected a refused correction beside the other repairs: {string.Join(", ", result.Fonts)}, {calls} calls.");
        using var repaired = PdfDocument.Open(result.Pdf, options: limits);
        if (!repaired.ReadPageEvidence().Single().Glyphs.SequenceEqual(pdf.ReadPageEvidence().Single().Glyphs))
            throw new InvalidDataException("A correction refused for the parser limit changed glyph evidence.");

        // The default limit has room for the same correction.
        if (Repair(original, options, "a correction within the default limit").Fonts[0] is not
            { Status: PdfFontEmbeddingStatus.Embedded, WidthCorrectedPages: [1] })
            throw new InvalidDataException("Expected the correction within the default parser limit.");
    }

    private static void Refuse(byte[] original, PdfCarrierRepairOptions options, PdfFontEmbeddingStatus status)
    {
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(options);
        if (result.Fonts is not [{ ObjectNumber: 5, WidthCorrectedPages: [] } font] || font.Status != status ||
            result.AppliedRepairs.Count != 0 || !result.Pdf.Span.SequenceEqual(original) ||
            !result.Inspection.Findings.Any(finding => finding.Kind == PdfA3FindingKind.FontNotEmbedded))
            throw new InvalidDataException($"Expected an unchanged carrier and {status}: {string.Join(", ", result.Fonts)}.");
    }
}
