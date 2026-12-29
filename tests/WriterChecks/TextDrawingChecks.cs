using System.Globalization;
using Blattkern;
using static TestFontFile;

internal static partial class FontMeasurementChecks
{
    private static void CheckTextDrawing(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(lato);
        var partial = document.RegisterFont(WithCmap(lato, (3, 10, Map12((' ', ' ', 2), ('9', '9', 406)))));
        var reference = new PdfDocumentBuilder();
        var referenceFont = reference.RegisterFont(lato);
        var page = document.AddPage(595, 842);
        var referencePage = reference.AddPage(595, 842);
        byte[] blank = document.Finish();

        Check(Expect<ArgumentNullException>(() => page.DrawText(null!, 12, "", 0, 0)).ParamName == "font", "Null drawing font.");
        Check(Expect<ArgumentNullException>(() => page.DrawText(font, 12, null!, 0, 0)).ParamName == "text", "Null drawing text.");
        Check(Expect<ArgumentException>(() => page.DrawText(referenceFont, 12, "", 0, 0)).ParamName == "font", "Foreign drawing font.");
        foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 14_400.000001, -14_400.000001 })
        {
            Check(Expect<ArgumentOutOfRangeException>(() => page.DrawText(font, 12, "", value, 0)).ParamName == "x", "Invalid text X.");
            Check(Expect<ArgumentOutOfRangeException>(() => page.DrawText(font, 12, "", 0, value)).ParamName == "baselineY", "Invalid baseline.");
        }
        foreach (double value in new[] { -1d, 0, 0.00000049, double.NaN, double.PositiveInfinity, 14_400.000001 })
            Check(Expect<ArgumentOutOfRangeException>(() => page.DrawText(font, value, "", 0, 0)).ParamName == "pointSize", "Invalid text size.");

        TextError(() => page.DrawText(partial, 12, "9 €", 1, 2), PdfTextError.MissingGlyph, 2, 0x20ac);
        TextError(() => page.DrawText(font, 12, "Mu\u0308ller", 1, 2), PdfTextError.UnsupportedScalar, 2, 0x308);
        TextError(() => page.DrawText(font, 12, "x😀\ud800", 1, 2), PdfTextError.UnsupportedScalar, 1, 0x1f600);
        foreach (char surrogate in new[] { '\ud800', '\udfff' })
            TextError(() => page.DrawText(font, 12, "A" + surrogate, 1, 2), PdfTextError.MalformedUtf16, 1, surrogate);
        string prefix = new('X', 4095);
        TextError(() => page.DrawText(font, 12, prefix + "\ud800", 1, 2), PdfTextError.MalformedUtf16, 4095, 0xd800);
        PdfError(() => page.DrawText(font, 12, prefix + "Y\ud800", 1, 2), PdfErrorCode.LimitExceeded);
        page.DrawText(font, 12, "", 0, 0);
        Check(blank.AsSpan().SequenceEqual(document.Finish()), "An empty or rejected run changed the blank snapshot.");

        const string candidate = "Brutto  1.234,56\u00a0€";
        for (int end = candidate.Length; end > 0; end--)
            document.MeasureText(font, 11, candidate[..end]);
        page.DrawText(font, 11, candidate, -0.0000001, 712.0234375);
        referencePage.DrawText(referenceFont, 11, candidate, 0, 712.023438);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            byte[] expected = reference.Finish();
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Check(document.Finish().AsSpan().SequenceEqual(expected),
                "Measurements, unused registrations, failed draws, geometry rounding or culture changed the text snapshot.");
            page.DrawText(partial, 12, "9", 10, 10);
            using var appended = PdfDocument.Open(document.Finish());
            Check(appended.ReadPageEvidence().Single().Glyphs.Last().Unicode == "9", "Drawing with a second font after Finish.");
        }
        finally { CultureInfo.CurrentCulture = culture; }

        CheckFractionalDrawnWidths(lato);
        CheckDrawingBudgets(lato);
        CheckArchivalBudget(lato);
    }

    private static void CheckFractionalDrawnWidths(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(Edit(lato, data =>
        {
            Put16(data, Table(data, "head") + 18, 2048);
            Put16(data, Table(data, "hmtx") + 4 * 3, 2);  // A rounds down to 0.976562.
            Put16(data, Table(data, "hmtx") + 4 * 98, 6); // i rounds up to 2.929688.
        }));
        const double right = 12_345.6789;
        string run = string.Concat(Enumerable.Repeat("Aii", 1200));
        double advance = document.MeasureText(font, 1000, run).Advance;
        var page = document.AddPage(14_400, 200);
        page.DrawText(font, 1000, run, right - advance, 91.25);
        using var pdf = PdfDocument.Open(document.Finish());
        var glyphs = pdf.ReadPageEvidence().Single().Glyphs;
        Check(glyphs.Count == run.Length, $"Expected {run.Length} drawn glyphs, got {glyphs.Count}.");
        Check(glyphs[0].Start.Y == 91.25 && Math.Abs(glyphs[0].Start.X - (right - advance)) < 0.000001 &&
            Math.Abs(glyphs[^1].End.X - right) < 0.000001,
            $"Expected a {advance} pt run ending at {right}, got {glyphs[0].Start} to {glyphs[^1].End}.");
    }

    private static void CheckDrawingBudgets(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(lato);
        var first = document.AddPage(300, 200);
        var second = document.AddPage(300, 200);
        string full = new('A', 4096);
        for (int i = 0; i < 4094; i++)
            (i % 2 == 0 ? first : second).DrawText(font, 10, i < 60 ? full : "i", 1, 2);

        // 249,794 scalars and 4,094 operations so far. The rejected runs must spend neither budget.
        PdfError(() => first.DrawText(font, 10, new string('W', 207), 1, 2), PdfErrorCode.LimitExceeded);
        second.DrawText(font, 10, new string('W', 206), 1, 2);
        PdfError(() => first.DrawText(font, 10, "X", 1, 2), PdfErrorCode.LimitExceeded);
        first.DrawLine(1, 2, 3, 4, 1);
        byte[] atLimit = document.Finish();
        PdfError(() => second.DrawLine(1, 2, 3, 4, 1), PdfErrorCode.LimitExceeded);
        first.DrawText(font, 10, "", 0, 0);
        document.MeasureText(font, 10, full);
        Check(document.Finish().AsSpan().SequenceEqual(atLimit), "Drawing budgets changed a snapshot at the combined limits.");
        using var pdf = PdfDocument.Open(atLimit);
        var evidence = pdf.ReadPageEvidence();
        Check(evidence.All(p => p.Error is null) && evidence.Sum(p => p.Glyphs.Count) == 250_000,
            "The complete mixed document at the supported limits must reopen.");
    }
    /// <summary>A document at every limit must leave room for an archival update with a figure on each page.</summary>
    private static void CheckArchivalBudget(byte[] lato)
    {
        var document = new PdfDocumentBuilder();
        var fonts = Enumerable.Range(0, 8).Select(_ => document.RegisterFont(lato)).ToArray();
        var pages = Enumerable.Range(0, 256).Select(_ => document.AddPage(300, 200)).ToArray();
        string all = string.Concat(Enumerable.Range(' ', 95).Concat(Enumerable.Range(0xc0, 64)).Select(code => (char)code));
        for (int i = 0; i < 4096; i++)
            pages[i % 256].DrawText(fonts[i / 256 % 8], 10.123456, all.Substring(i % 99, 60), 1.123456, 2.123456);
        for (int i = 0; i < 1024; i++)
            pages[i % 256].LinkToPage(new(0.123456, 1.123456, 98.123456, 49.123456), pages[i * 7 % 256]);

        using var pdf = PdfDocument.Open(document.Finish());
        using var output = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest("data.csv", "text/csv", new MemoryStream([1]), 1)
        {
            Relationship = "Data", ModificationTime = DateTimeOffset.UnixEpoch,
            Figures = [.. Enumerable.Range(1, 256).Select(number => new PdfFigure(number, new(1, 1, 2, 2)))]
        }, output, new PdfWriteOptions
        {
            Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()) { Metadata = new PdfA3Metadata { Title = "Links" } }
        });
        using var updated = PdfDocument.Open(output.ToArray());
        Check(updated.ListFigureAttachments().Count == 256, "Expected a figure on every page.");
    }
}
