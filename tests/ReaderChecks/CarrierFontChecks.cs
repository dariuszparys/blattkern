using Blattkern;

internal static class CarrierFontChecks
{
    internal static void Run(string fixtures)
    {
        byte[] lato = File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf"));
        var options = new PdfCarrierRepairOptions { Repairs = PdfCarrierRepairs.EmbedTrueTypeFonts, FontResolver = _ => lato };
        const string font = "<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 65 /LastChar 66 /Widths [677 999] /Encoding /WinAnsiEncoding >>";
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
