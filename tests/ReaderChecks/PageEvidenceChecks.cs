using Blattkern;

internal static class PageEvidenceChecks
{
    internal static void Run()
    {
        // Four pages share inherited resources. The first page splits Tf across two content streams.
        var bytes = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /MediaBox [0 0 300 500] /Resources << /Font << /F 8 0 R >> >> /Kids [3 0 R 4 0 R 5 0 R 6 0 R] /Count 4 >>",
            "<< /Type /Page /Parent 2 0 R /CropBox [10 20 300 450] /Rotate 90 /Contents [7 0 R 9 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 10 0 R >>",
            "<< /Type /Page /Parent 2 0 R /Contents 11 0 R >>",
            "<< /Type /Page /Parent 2 0 R >>",
            TestPdfFile.Stream("BT /F"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            TestPdfFile.Stream("12 Tf 3 Tr 1 0 0 1 30 40 Tm (AB) Tj ET"),
            TestPdfFile.Stream("BI /W 1 /H 1 /BPC 8 /CS /G ID x EI"),
            TestPdfFile.Stream("BT /Missing 12 Tf (x) Tj ET"),
        ]);
        IReadOnlyList<PdfPageEvidence> pages;
        using (var document = PdfDocument.Open(bytes))
        {
            pages = document.ReadPageEvidence();
            try
            {
                document.ReadPageEvidence(new CancellationToken(true));
                throw new InvalidDataException("Page evidence ignored cancellation.");
            }
            catch (OperationCanceledException) { }
        }
        var first = pages[0];
        if (first.Glyphs is not [var a, var b] || first.CropBox != new PdfPageBounds(0, 0, 430, 290) ||
            first.Rotation != 90 || a.Unicode != "A" || b.Unicode != "B" || !a.HasUnicodeMapping || !b.HasUnicodeMapping ||
            a.Sequence != 0 || b.Sequence != 1 ||
            a.Start != new PdfPagePoint(20, 270) || a.End != b.Start || a.PointSize != 12 ||
            a.Orientation != PdfGlyphOrientation.Rotate90 || a.RenderingMode != PdfTextRenderingMode.Neither)
            throw new InvalidDataException("Incorrect rotated text evidence.");
        if (pages.Count != 4 || pages[1] is not { Number: 2, Glyphs.Count: 0, ImageCount: 1, Error: null } ||
            pages[2] is not { Number: 3, Glyphs.Count: 0, Error: PdfErrorCode.MalformedPdf } ||
            pages[3] is not { Number: 4, Glyphs.Count: 0, ImageCount: 0, Error: null })
            throw new InvalidDataException("Incorrect evidence for an image-only, unreadable or blank page.");

        CheckUnicodeMappings();
    }

    private static void CheckUnicodeMappings()
    {
        var bytes = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /MediaBox [0 0 300 500] /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /Resources << /Font << /Partial 5 0 R /Missing 6 0 R /Simple 9 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT /Partial 10 Tf <004100350042> Tj /Missing 10 Tf 3 Tr <0037> Tj /Simple 10 Tf 0 Tr <80818283> Tj ET"),
            "<< /Type /Font /Subtype /Type0 /Encoding /Identity-H /DescendantFonts [7 0 R] /ToUnicode 8 0 R >>",
            "<< /Type /Font /Subtype /Type0 /Encoding /Identity-H /DescendantFonts [7 0 R] >>",
            "<< /Type /Font /Subtype /CIDFontType2 /DW 1000 /W [53 [600]] >>",
            TestPdfFile.Stream("2 beginbfchar <0041> <00660069> <0042> <FFFD> endbfchar"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding << /BaseEncoding /WinAnsiEncoding /Differences [129 /adieresis /unknownName /uniFFFD] >> >>",
        ]);
        using var document = PdfDocument.Open(bytes);
        var page = document.ReadPageEvidence().Single();
        if (page.Error is not null || page.Glyphs is not [
            { Unicode: "fi", HasUnicodeMapping: true },
            { Unicode: "\uFFFD", HasUnicodeMapping: false } missingDigit,
            { Unicode: "\uFFFD", HasUnicodeMapping: true } explicitReplacement,
            { Unicode: "\uFFFD", HasUnicodeMapping: false, RenderingMode: PdfTextRenderingMode.Neither },
            { Unicode: "€", HasUnicodeMapping: true },
            { Unicode: "ä", HasUnicodeMapping: true },
            { Unicode: "\uFFFD", HasUnicodeMapping: false },
            { Unicode: "\uFFFD", HasUnicodeMapping: true }
        ] || missingDigit.End.X - missingDigit.Start.X != 6 || missingDigit.End != explicitReplacement.Start)
            throw new InvalidDataException("Incorrect Unicode mapping evidence or glyph advance.");
    }
}
