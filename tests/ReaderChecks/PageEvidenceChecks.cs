using Blattkern;

internal static class PageEvidenceChecks
{
    internal static void Run(string fixtures)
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

        CheckInheritance();
        CheckResourceDictionaries();
        CheckPageDiagnostics();
        CheckUnicodeMappings();
        CheckEmptyMappings(fixtures);
    }

    private static void CheckInheritance()
    {
        const string boxes = "/MediaBox [0 0 300 500] /CropBox [10 10 290 490]";
        static PdfDocument Open(string entries, string geometry = boxes) => PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count 1 /Kids [3 0 R] {geometry} /Rotate 90 /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R {entries} >>",
            TestPdfFile.Stream("BT /F1 12 Tf 25 25 Td (Invoice) Tj ET"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "null", "0"
        ]));

        using var control = Open("");
        var expected = control.ReadPageEvidence().Single();
        var findings = control.InspectPdfA3Carrier().Findings;
        if (expected is not { Rotation: 90, Error: null } || expected.CropBox != new PdfPageBounds(0, 0, 480, 280) ||
            string.Concat(expected.Glyphs.Select(g => g.Unicode)) != "Invoice" ||
            findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }])
            throw new InvalidDataException("Invalid control for inherited page properties.");
        foreach (string key in new[] { "MediaBox", "CropBox", "Rotate", "Resources" })
        foreach (string value in new[] { "null", "6 0 R" })
        {
            using var pdf = Open($"/{key} {value}");
            var actual = pdf.ReadPageEvidence().Single();
            if (actual.Error != null || actual.ErrorMessage != null || actual.CropBox != expected.CropBox ||
                actual.Rotation != expected.Rotation || !actual.Glyphs.SequenceEqual(expected.Glyphs) ||
                !pdf.InspectPdfA3Carrier().Findings.SequenceEqual(findings))
                throw new InvalidDataException($"Lost inherited /{key} for {value}.");
        }

        using var local = Open("/Rotate 7 0 R /MediaBox [0 0 200 300] /CropBox [0 0 210 250]");
        if (local.ReadPageEvidence().Single() is not { Rotation: 0, Error: null, CropBox: { Right: 200, Top: 250 } })
            throw new InvalidDataException("Ignored an explicit page override.");
        using var fallback = Open("/CropBox 6 0 R", "/MediaBox [0 0 300 500]");
        if (fallback.ReadPageEvidence().Single() is not { Error: null, CropBox: { Right: 500, Top: 300 } })
            throw new InvalidDataException("Missing crop box did not default to the media box.");
        using var missing = Open("/MediaBox null", "");
        if (missing.ReadPageEvidence().Single().Error != PdfErrorCode.MalformedPdf)
            throw new InvalidDataException("Accepted a page without a media box.");
        foreach (string entry in new[] { "/MediaBox []", "/CropBox 99 0 R", "/Rotate 45", "/Rotate /Wrong", "/Resources << >>", "/Resources 5" })
        {
            using var pdf = Open(entry);
            if (pdf.ReadPageEvidence().Single() is not { Error: PdfErrorCode.MalformedPdf, Glyphs.Count: 0 })
                throw new InvalidDataException($"Lost page diagnostic for {entry}.");
        }

        // A broken default must not prevent a sibling with a valid override from being read.
        using var siblings = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R] /MediaBox [0 0 300 500] /Rotate 90 >>",
            "<< /Type /Pages /Parent 2 0 R /Count 2 /Kids [4 0 R 5 0 R] /MediaBox null /Rotate 6 0 R /CropBox 99 0 R >>",
            "<< /Type /Page /Parent 3 0 R >>",
            "<< /Type /Page /Parent 3 0 R /CropBox [0 0 200 400] >>", "null"
        ]));
        if (siblings.ReadPageEvidence() is not [{ Error: PdfErrorCode.MalformedPdf },
            { Error: null, Rotation: 90, CropBox: { Right: 400, Top: 200 } }])
            throw new InvalidDataException("A bad inherited reference affected a sibling page.");
    }

    private static void CheckResourceDictionaries()
    {
        const string font = "/Font << /F1 7 0 R >>";
        const string dictionary = $"<< {font} >>";
        // A stream header can contain a usable font. Its dictionary alone must not supply page resources.
        const string stream = $"<< {font} /Length 0 >>\nstream\n\nendstream";
        foreach (string parent in new[] { dictionary, stream })
        foreach (string entry in new[] { "", "/Resources null", "/Resources 8 0 R" })
        {
            using var pdf = PdfDocument.Open(TestPdfFile.Build([
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /MediaBox [0 0 300 500] /Resources 5 0 R /Kids [3 0 R 4 0 R] /Count 2 >>",
                $"<< /Type /Page /Parent 2 0 R /Contents 6 0 R {entry} >>",
                $"<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Resources {dictionary} >>",
                parent, TestPdfFile.Stream("BT /F1 12 Tf (Invoice) Tj ET"),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "null"
            ]));
            var pages = pdf.ReadPageEvidence();
            if (pages.Count != 2 || pages[1].Error != null || string.Concat(pages[1].Glyphs.Select(g => g.Unicode)) != "Invoice")
                throw new InvalidDataException("A valid resource override lost its text.");
            if (parent == stream)
            {
                if (pages[0] is not { Error: PdfErrorCode.MalformedPdf, Glyphs.Count: 0, ImageCount: 0 })
                    throw new InvalidDataException($"Accepted a stream as inherited page resources for '{entry}'.");
            }
            else if (pages[0].Error != null || !pages[0].Glyphs.SequenceEqual(pages[1].Glyphs))
                throw new InvalidDataException($"Lost a valid indirect resource dictionary for '{entry}'.");
        }
    }

    private static void CheckPageDiagnostics()
    {
        // Neither the blank page nor the inline image needs a named resource.
        foreach (string entry in new[] { "/Resources 5", "/Resources 7 0 R", "/Resources 8 0 R",
            "/Rotate 0.0", "/Rotate 0.5", "/Rotate 8 0 R" })
        {
            using var pdf = PdfDocument.Open(TestPdfFile.Build([
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /MediaBox [0 0 300 500] /Rotate 90 /Resources << >> /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
                $"<< /Type /Page /Parent 2 0 R {entry} >>",
                $"<< /Type /Page /Parent 2 0 R {entry} /Contents 6 0 R >>",
                "<< /Type /Page /Parent 2 0 R /Contents 6 0 R >>",
                TestPdfFile.Stream("BI /W 1 /H 1 /BPC 8 /CS /G ID x EI"),
                TestPdfFile.Stream(""), "/Wrong"
            ]));
            if (pdf.ReadPageEvidence() is not [
                { Error: PdfErrorCode.MalformedPdf, Glyphs.Count: 0, ImageCount: 0 },
                { Error: PdfErrorCode.MalformedPdf, Glyphs.Count: 0, ImageCount: 0 },
                { Error: null, Rotation: 90, ImageCount: 1 }])
                throw new InvalidDataException($"Incorrect page diagnostics for {entry}.");
        }
    }

    private static void CheckEmptyMappings(string fixtures)
    {
        using var sample = PdfDocument.Open(Path.Combine(fixtures, "corpus", "files", "weasyprint-arabic.pdf"));
        var page = sample.ReadPageEvidence().Single();
        var glyphs = page.Glyphs;
        // Poppler's pdftotext -bbox reports these horizontal bounds. One of the
        // five source codes with empty destinations occurs twice.
        if (page.Error != null || glyphs.Count != 13 || glyphs.Count(g => g.Unicode == "") != 6 ||
            glyphs.Any(g => !g.HasUnicodeMapping) ||
            !string.Concat(glyphs.Select(g => g.Unicode)).Contains("habibi", StringComparison.Ordinal) ||
            Math.Abs(glyphs[0].Start.X - 62.25) > 0.001 || Math.Abs(glyphs[5].End.X - 100.146) > 0.001 ||
            Math.Abs(glyphs[^1].Start.X - 118.995) > 0.001 || Math.Abs(glyphs[^1].End.X - 125.343) > 0.001)
            throw new InvalidDataException("Incorrect WeasyPrint text or glyph positions.");

        static PdfPageEvidence Read(string map)
        {
            using var pdf = PdfDocument.Open(TestPdfFile.Build([
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /MediaBox [0 0 300 500] /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /Resources << /Font << /F 5 0 R >> >> /Contents 4 0 R >>",
                TestPdfFile.Stream("BT /F 10 Tf (ABC) Tj ET"),
                "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding /ToUnicode 6 0 R >>",
                TestPdfFile.Stream(map)
            ]));
            return pdf.ReadPageEvidence().Single();
        }

        foreach (string map in new[] { "1 beginbfchar <42> <> endbfchar",
            "1 beginbfrange <41> <43> [<0041> <> <0043>] endbfrange", "1 beginbfrange <42> <42> <> endbfrange" })
            if (Read(map).Glyphs is not [{ Unicode: "A" }, { Unicode: "", HasUnicodeMapping: true, Sequence: 1 } empty,
                { Unicode: "C" } next] || empty.Start.X != 6 || empty.End.X != 12 || next.Start != empty.End)
                throw new InvalidDataException("An empty mapping must override the encoding and retain its advance.");

        foreach (string map in new[] { "1 beginbfchar <42> <00> endbfchar", "1 beginbfchar <42> <D800> endbfchar",
            "1 beginbfrange <41> <42> <> endbfrange", "1 beginbfrange <42> <41> <> endbfrange",
            "1 beginbfrange <42> <0042> <> endbfrange", "1 beginbfrange <0041> <42> [<> <0042>] endbfrange",
            "1 beginbfrange <41> <42> [<>] endbfrange", "1 beginbfrange <41> <42> [<> <01>] endbfrange",
            "1 beginbfrange <41> <42> <FFFF> endbfrange" })
            if (Read(map) is not { Error: PdfErrorCode.MalformedPdf, Glyphs.Count: 0 })
                throw new InvalidDataException("Accepted an invalid ToUnicode mapping.");

        try { Read("1 beginbfchar <42> <> endbfchar 1 beginbfrange <0000> <FFFF> <0000> endbfrange"); }
        catch (PdfException error) when (error.Code == PdfErrorCode.LimitExceeded) { return; }
        throw new InvalidDataException("Empty destinations must count against the mapping limit.");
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
