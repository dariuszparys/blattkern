using Blattkern;

internal static class CarrierFontChecks
{
    internal static void Run(string fixtures)
    {
        byte[] lato = File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf"));
        var options = new PdfCarrierRepairOptions { Repairs = PdfCarrierRepairs.EmbedTrueTypeFonts, FontResolver = _ => lato };
        const string font = "<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 65 /LastChar 66 /Widths [677 999] /Encoding /WinAnsiEncoding >>";
        CheckRenderingModes(font, options);
        byte[] original = Carrier(font, "BT /F 12 Tf [(A) 10 (A)] TJ ET");
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(options);
        if (result.Fonts is not [{ BaseFont: "Lato-Regular", Status: PdfFontEmbeddingStatus.Embedded, ObjectNumber: 5, Page: 1 }] ||
            result.Inspection.Findings.Count != 0 || !result.Pdf.Span.StartsWith(original) || result.Pdf.Span.IndexOf(lato) < 0 ||
            !result.Pdf.Span.SequenceEqual(pdf.RepairPdfA3Carrier(options).Pdf.Span))
            throw new InvalidDataException("Embedding a compatible supplied font failed.");
        using var reopened = PdfDocument.Open(result.Pdf);
        if (!reopened.ReadPageEvidence().Single().Glyphs.SequenceEqual(pdf.ReadPageEvidence().Single().Glyphs) ||
            !reopened.RepairPdfA3Carrier(options).Pdf.Span.SequenceEqual(result.Pdf.Span))
            throw new InvalidDataException("Embedding changed glyph evidence or repeated the update.");

        CheckRefusal(original, options with { FontResolver = _ => null }, PdfFontEmbeddingStatus.Unavailable);
        var restricted = TestFontFile.Edit(lato, data => TestFontFile.Put16(data, TestFontFile.Table(data, "OS/2") + 8, 2));
        CheckRefusal(original, options with { FontResolver = _ => restricted }, PdfFontEmbeddingStatus.EmbeddingForbidden);
        CheckRefusal(Carrier(font, "BT /F 12 Tf (B) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
        CheckRefusal(Carrier(font.Replace("Lato-Regular", "DifferentFont"), "BT /F 12 Tf (A) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMapping);
        CheckRefusal(Carrier(font.Replace("WinAnsiEncoding", "CustomEncoding"), "BT /F 12 Tf (A) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMapping);
        CheckRefusal(original, options with { FontResolver = _ => new byte[16] }, PdfFontEmbeddingStatus.UnsupportedFont);
        // The form inherits the selected font. Its first invocation uses a different font,
        // so a cache keyed only by the form reference would miss the later incompatible B.
        byte[] inherited = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R /G 7 0 R >> /XObject << /X 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT /G 12 Tf ET /X Do BT /F 12 Tf ET /X Do"), font,
            TestPdfFile.Stream("BT (B) Tj ET").Replace("<< /Length", "<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Length"),
            font.Replace("677 999", "677 646.5")
        ], version: "1.7");
        using var shared = PdfDocument.Open(inherited);
        var sharedResult = shared.RepairPdfA3Carrier(options);
        if (!sharedResult.Fonts.Any(f => f.ObjectNumber == 5 && f.Status == PdfFontEmbeddingStatus.IncompatibleMetrics))
            throw new InvalidDataException("Missed the inherited font on a repeated form.");
        using var unused = PdfDocument.Open(Carrier(font, "BT /F 12 Tf [() 15] TJ () Tj ET"));
        if (unused.InspectPdfA3Carrier().Findings.Count != 0 ||
            unused.RepairPdfA3Carrier(options with { FontResolver = _ => throw new Exception("Resolved an unused font.") }).Fonts.Count != 0)
            throw new InvalidDataException("An unused font was reported.");
        CheckRefusal(Carrier(font.Replace("677 999", "677 /bad"), "BT /F 12 Tf (A) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
        const string mac = "<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 189 /LastChar 189 /Widths [808] /Encoding /MacRomanEncoding >>";
        CheckRefusal(Carrier(mac, "BT /F 12 Tf <BD> Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMapping);
        using var currency = PdfDocument.Open(Carrier(mac.Replace("189", "219").Replace("808", "580"), "BT /F 12 Tf <DB> Tj ET"));
        if (currency.RepairPdfA3Carrier(options).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }] ||
            currency.ReadPageEvidence().Single().Glyphs.Single().Unicode != "¤")
            throw new InvalidDataException("The PDF MacRoman currency glyph was not preserved.");
        using var space = PdfDocument.Open(Carrier(mac.Replace("189", "202").Replace("808", "256"), "BT /F 12 Tf <CA> Tj ET"));
        if (space.RepairPdfA3Carrier(options).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }] ||
            space.ReadPageEvidence().Single().Glyphs.Single().Unicode != "\u00a0")
            throw new InvalidDataException("The PDF MacRoman nonbreaking space must use the space glyph.");
    }

    private static void CheckRenderingModes(string font, PdfCarrierRepairOptions options)
    {
        const string ocr = "BT 3 Tr /F 12 Tf (A) Tj /G 12 Tf (A) Tj ET";
        const string page = "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>";
        const string resources = "/MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R /G 6 0 R >> >>";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count 1 /Kids [3 0 R] {resources} >>",
            page, TestPdfFile.Stream(ocr), font, font.Replace("Lato-Regular", "OcrOnly")
        ];
        byte[] carrier = TestPdfFile.Build(objects, version: "1.7");
        CheckInvisible(carrier, options);
        using var scan = PdfDocument.Open(carrier);
        if (scan.ReadPageEvidence().Single().Glyphs is not
            [{ Unicode: "A", RenderingMode: PdfTextRenderingMode.Neither }, { Unicode: "A", RenderingMode: PdfTextRenderingMode.Neither }])
            throw new InvalidDataException("The searchable OCR layer lost its text or rendering mode.");

        // The second page shares the fonts but starts in the default rendering mode.
        objects[1] = $"<< /Type /Pages /Count 2 /Kids [3 0 R 7 0 R] {resources} >>";
        using var mixed = PdfDocument.Open(TestPdfFile.Build([.. objects, "<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>",
            TestPdfFile.Stream("BT /F 12 Tf (A) Tj ET")], version: "1.7"));
        if (mixed.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded,
            Message: "Page 2 uses the font Lato-Regular, which is not embedded." }])
            throw new InvalidDataException("Expected only the font rendered on page 2.");
        var repaired = mixed.RepairPdfA3Carrier(options);
        if (repaired.Fonts is not [{ ObjectNumber: 5, Page: 2, Status: PdfFontEmbeddingStatus.Embedded }] ||
            repaired.AppliedRepairs.Count != 1 || repaired.Inspection.Findings.Count != 0)
            throw new InvalidDataException("A mixed document must embed only the rendered font.");

        CheckInvisible(Carrier(font, "BT /F 12 Tf 3 Tr [(A)] TJ (A) ' 0 0 (A) \" ET"), options);
        CheckInvisible(Carrier(font, "BT 3 Tr /F 12 Tf ET q BT 0 Tr ET Q BT (A) Tj ET"), options);
        CheckFormModes(font, options);
        CheckTilingPatternModes(font, options);
        foreach (int mode in new[] { 0, 1, 2, 4, 5, 6, 7 })
        {
            using var rendered = PdfDocument.Open(Carrier(font, $"BT /F 12 Tf 3 Tr (A) Tj {mode} Tr (A) Tj ET"));
            if (rendered.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }])
                throw new InvalidDataException($"Missed the later use in rendering mode {mode}.");
        }

        // B has the wrong width. Embedding changes the whole font, so validate its codes in either order.
        CheckRefusal(Carrier(font, "BT /F 12 Tf 3 Tr (B) Tj 0 Tr (A) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
        CheckRefusal(Carrier(font, "BT /F 12 Tf (A) Tj 3 Tr (B) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);

        using var invalid = PdfDocument.Open(Carrier(font, "BT /F 12 Tf 3 Tr 8 Tr (A) Tj ET"));
        try
        {
            invalid.InspectPdfA3Carrier();
            throw new InvalidDataException("An invalid Tr operand retained the OCR exemption.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf) { }
    }

    private static void CheckFormModes(string font, PdfCarrierRepairOptions options)
    {
        // The form inherits the rendering mode and selects its font through a graphics state.
        // Its own change to Tr must not escape to the caller or affect a subsequent invocation.
        byte[] WithForm(string content) => TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << /X 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream(content), font,
            TestPdfFile.Stream("/S gs BT (A) Tj 0 Tr ET").Replace("<< /Length",
                "<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /ExtGState << /S << /Font [5 0 R 12] >> >> >> /Length")
        ], version: "1.7");
        CheckInvisible(WithForm("BT 3 Tr ET /X Do /X Do"), options);
        using var shared = PdfDocument.Open(WithForm("q BT 3 Tr ET /X Do Q /X Do"));
        if (shared.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }] ||
            shared.RepairPdfA3Carrier(options).Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.Embedded }])
            throw new InvalidDataException("Missed the visible invocation of a shared form.");
    }

    private static void CheckTilingPatternModes(string font, PdfCarrierRepairOptions options)
    {
        // The page and the pattern share F. The pattern starts in fill mode, and
        // the page must still be in OCR mode when it shows G after the fill.
        byte[] WithPattern(string text) => TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R /G 7 0 R >> /Pattern << /P 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT 3 Tr /F 12 Tf (A) Tj ET /Pattern cs /P scn 0 0 100 100 re f 0 g BT /G 12 Tf (A) Tj ET"), font,
            TestPdfFile.Stream($"BT /F 12 Tf {text} ET").Replace("<< /Length",
                "<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /Resources << /Font << /F 5 0 R >> >> /Length"),
            font.Replace("Lato-Regular", "OcrOnly")
        ], version: "1.7");
        using var visible = PdfDocument.Open(WithPattern("(A) Tj"));
        if (visible.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }] ||
            visible.RepairPdfA3Carrier(options).Fonts is not [{ ObjectNumber: 5, Page: 1, Status: PdfFontEmbeddingStatus.Embedded }])
            throw new InvalidDataException("A tiling pattern must use its own text rendering mode.");
        CheckInvisible(WithPattern("3 Tr (A) Tj 0 Tr"), options);
    }

    private static void CheckInvisible(byte[] carrier, PdfCarrierRepairOptions options)
    {
        using var pdf = PdfDocument.Open(carrier);
        if (pdf.InspectPdfA3Carrier().Findings.Count != 0)
            throw new InvalidDataException("An invisible-only font failed inspection.");
        var result = pdf.RepairPdfA3Carrier(options with { FontResolver = _ => throw new InvalidDataException("Resolved an OCR font.") });
        if (result.Fonts.Count != 0 || result.AppliedRepairs.Count != 0 || result.Inspection.Findings.Count != 0 ||
            !result.Pdf.Span.SequenceEqual(carrier))
            throw new InvalidDataException("An invisible-only font triggered a repair.");
    }

    private static void CheckRefusal(byte[] original, PdfCarrierRepairOptions options, PdfFontEmbeddingStatus status)
    {
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(options);
        if (result.Fonts.Count != 1 || result.Fonts[0].Status != status || result.AppliedRepairs.Count != 0 ||
            !result.Pdf.Span.SequenceEqual(original) || !result.Inspection.Findings.Any(f => f.Kind == PdfA3FindingKind.FontNotEmbedded))
            throw new InvalidDataException($"Expected an unmodified carrier and the typed font result {status}.");
    }

    private static byte[] Carrier(string font, string content) => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R >> >> /Contents 4 0 R >>",
        TestPdfFile.Stream(content), font
    ], version: "1.7");
}
