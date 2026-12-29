using System.Globalization;
using Blattkern;

internal static class PageWriterChecks
{
    // tests/page_writer.py reads and renders this fixture independently.
    internal static byte[] CreateFixture()
    {
        var document = new PdfDocumentBuilder();
        var first = document.AddPage(200.5, 120.25);
        first.DrawLine(10.5, 20.25, 100.5, 20.25, 2.5);
        var second = document.AddPage(96, 72);
        first.DrawLine(160, 80, 160, 105, 3);
        second.DrawLine(-10, 60, 20, 60, 4);
        second.DrawLine(32, 16, 64, 48, 2);
        second.DrawLine(80, 20, 80, 20, 8);
        return document.Finish();
    }

    internal static void Run()
    {
        CheckSnapshots();
        CheckGeometry();
        CheckPageLinks();
        CheckLimits();
        CheckOutputLimit();
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            byte[] expected = CreateFixture();
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Check(CreateFixture().AsSpan().SequenceEqual(expected), "Page output changed with the process culture.");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static void CheckSnapshots()
    {
        var document = new PdfDocumentBuilder();
        Expect<InvalidOperationException>(() => document.Finish());
        var page = document.AddPage(3, 14_400);
        byte[] blank = document.Finish();
        using (var reopened = PdfDocument.Open(blank))
            Check(reopened.ReadPageEvidence() is [{ Error: null, CropBox: var box }] &&
                box == new PdfPageBounds(0, 0, 3, 14_400), "Blank page or boundary dimensions changed.");

        byte[] originalBlank = (byte[])blank.Clone();
        byte[] secondSnapshot = document.Finish();
        Check(secondSnapshot.AsSpan().SequenceEqual(blank), "Repeated snapshots differ.");
        secondSnapshot[0] ^= 0xff;
        Check(document.Finish().AsSpan().SequenceEqual(originalBlank), "Caller mutation changed a later snapshot.");

        page.DrawLine(1, 2, 1, 10, 1);
        Check(!originalBlank.AsSpan().SequenceEqual(document.Finish()), "Drawing after Finish had no effect.");
        Check(originalBlank.AsSpan().SequenceEqual(blank), "A previously returned snapshot changed.");
    }

    private static void CheckGeometry()
    {
        var document = new PdfDocumentBuilder();
        var page = document.AddPage(2.9999999, 14_400);
        byte[] blank = document.Finish();
        foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity,
                     14_400.0000001, -14_400.0000001 })
        {
            OutOfRange("width", () => document.AddPage(value, 3));
            OutOfRange("height", () => document.AddPage(3, value));
            OutOfRange("x1", () => page.DrawLine(value, 0, 0, 0, 1));
            OutOfRange("y1", () => page.DrawLine(0, value, 0, 0, 1));
            OutOfRange("x2", () => page.DrawLine(0, 0, value, 0, 1));
            OutOfRange("y2", () => page.DrawLine(0, 0, 0, value, 1));
            OutOfRange("strokeWidth", () => page.DrawLine(0, 0, 0, 0, value));
        }
        OutOfRange("width", () => document.AddPage(2.9999994, 3));
        OutOfRange("height", () => document.AddPage(3, 0));
        foreach (double width in new[] { -1d, 0d, 0.00000049 })
            OutOfRange("strokeWidth", () => page.DrawLine(0, 0, 0, 0, width));
        Check(document.Finish().AsSpan().SequenceEqual(blank), "An invalid page or line changed the document.");

        // Fractions ending in .0078125 and .0234375 are exact binary midpoints at six places.
        page.DrawLine(-0d, -0.0000001, -0.0078125, 0.0234375, 0.0000006);
        page.DrawLine(-14_400, -14_400, 14_400, 14_400, 14_400);
        var rounded = new PdfDocumentBuilder();
        var same = rounded.AddPage(3, 14_400);
        same.DrawLine(0, 0, -0.007812, 0.023438, 0.000001);
        same.DrawLine(-14_400, -14_400, 14_400, 14_400, 14_400);
        Check(document.Finish().AsSpan().SequenceEqual(rounded.Finish()), "Geometry rounding or signed zero changed output.");
    }

    // report_conformance.py checks the written links with qpdf and veraPDF.
    private static void CheckPageLinks()
    {
        var document = new PdfDocumentBuilder();
        var first = document.AddPage(100, 50);
        var second = document.AddPage(200, 300.5);
        byte[] plain = document.Finish();
        var foreign = new PdfDocumentBuilder().AddPage(100, 50);
        Expect<ArgumentNullException>(() => first.LinkToPage(new(0, 0, 100, 50), null!));
        Expect<ArgumentException>(() => first.LinkToPage(new(0, 0, 100, 50), foreign));
        foreach (var area in new PdfPageBounds[] { new(double.NaN, 0, 1, 1), new(0, 0, double.PositiveInfinity, 1), new(-0.1, 0, 1, 1), new(0, -0.1, 1, 1),
                     new(0, 0, 100.1, 1), new(0, 0, 1, 50.1), new(1, 1, 1, 2), new(1, 2, 2, 1), new(1, 1, 1.0000001, 2) })
            OutOfRange("area", () => first.LinkToPage(area, second));
        Check(document.Finish().AsSpan().SequenceEqual(plain), "An invalid link changed the document.");

        first.LinkToPage(new(-0.0000001, 0, 100.0000001, 50), second);
        first.LinkToPage(new(1.5, 2, 3, 4), first);
        second.LinkToPage(new(1, 2, 3, 4), first);
        byte[] linked = document.Finish();
        string text = System.Text.Encoding.Latin1.GetString(linked);
        foreach (string expected in new[]
                 {
                     "/Annots [7 0 R 8 0 R] >>\nendobj\n4 0 obj", "/Annots [9 0 R] >>\nendobj\n6 0 obj",
                     "7 0 obj\n<< /Type /Annot /Subtype /Link /Rect [0 0 100 50] /Border [0 0 0] /F 4 /Dest [5 0 R /XYZ 0 300.5 null] >>",
                     "8 0 obj\n<< /Type /Annot /Subtype /Link /Rect [1.5 2 3 4] /Border [0 0 0] /F 4 /Dest [3 0 R /XYZ 0 50 null] >>",
                     "9 0 obj\n<< /Type /Annot /Subtype /Link /Rect [1 2 3 4] /Border [0 0 0] /F 4 /Dest [3 0 R /XYZ 0 50 null] >>"
                 })
            Check(text.Contains(expected, StringComparison.Ordinal), $"Expected {expected}");
        using var pdf = PdfDocument.Open(linked);
        Check(pdf.InspectPdfA3Carrier().Findings.Count == 0 && pdf.ListFigureAttachments().Count == 0, "A link must not prevent archival use.");


        // The maximum number of links must leave room for an archival update with a figure on every page.
        for (int i = 2; i < 256; i++) document.AddPage(100, 50).LinkToPage(new(0.123456, 1.123456, 98.123456, 49.123456), second);
        for (int i = 257; i < 1024; i++) first.LinkToPage(new(0.123456, 1.123456, 98.123456, 49.123456), second);
        ExpectLimit(() => first.LinkToPage(new(0, 0, 1, 1), second));
        for (int i = 0; i < 4096; i++) first.DrawLine(-14_399.123456, -14_399.654321, 14_399.123456, 14_399.654321, 14_398.123456);
        using var full = PdfDocument.Open(document.Finish());
        using var output = new MemoryStream();
        full.WriteWithAttachment(new PdfAttachmentRequest("data.csv", "text/csv", new MemoryStream([1]), 1)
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

    private static void CheckLimits()
    {
        var document = new PdfDocumentBuilder();
        var pages = new PdfPageBuilder[256];
        for (int i = 0; i < pages.Length; i++)
            pages[i] = document.AddPage(14_399.123456, 14_399.654321);

        OutOfRange("strokeWidth", () => pages[0].DrawLine(0, 0, 1, 1, 0));
        // A coincident segment also counts. The remaining operations span all pages.
        pages[0].DrawLine(1, 1, 1, 1, 1);
        for (int i = 1; i < 4096; i++)
            pages[i % pages.Length].DrawLine(-14_399.123456, -14_399.654321, 14_399.123456, 14_399.654321, 14_398.123456);

        byte[] atLimit = document.Finish();
        using var pdf = PdfDocument.Open(atLimit);
        var evidence = pdf.ReadPageEvidence();
        Check(evidence.Count == 256 && evidence.All(p => p.Error is null) && atLimit.Length <= 32 * 1024 * 1024,
            "The complete line document at the supported limits must fit and reopen.");
        ExpectLimit(() => document.AddPage(3, 3));
        ExpectLimit(() => pages[0].DrawLine(0, 0, 1, 1, 1));
        Check(document.Finish().AsSpan().SequenceEqual(atLimit), "Exceeding a resource limit changed the document.");
    }

    // The page and line budgets keep public line-only documents below this separate byte ceiling.
    private static void CheckOutputLimit()
    {
        const int limit = 32 * 1024 * 1024;
        using var output = new MemoryStream(limit);
        output.SetLength(limit - 1);
        output.Position = output.Length;
        ExpectLimit(() => PdfPageWriter.WriteBytes(output, "ab"u8));
        Check(output.Length == limit - 1, "An oversized write must leave the snapshot buffer untouched.");
        PdfPageWriter.WriteBytes(output, "a"u8);
        Check(output.Length == limit, "The final byte within the PDF output budget must fit.");
        ExpectLimit(() => PdfPageWriter.WriteBytes(output, "b"u8));
    }

    private static void OutOfRange(string name, Action action) =>
        Check(Expect<ArgumentOutOfRangeException>(action).ParamName == name, $"Incorrect parameter name for {name}.");

    private static void ExpectLimit(Action action) =>
        Check(Expect<PdfException>(action).Code == PdfErrorCode.LimitExceeded, "Incorrect resource-limit diagnostic.");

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
