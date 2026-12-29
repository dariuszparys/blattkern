using System.Text;
using Blattkern;

// Areas of a page that the writer links to their data.
internal static partial class PageLinkChecks
{
    private static readonly PdfPageBounds Upper = new(30, 110, 270, 180), Lower = new(30, 20, 270, 90);

    private static void CheckFigureLinks(string fixtures)
    {
        CheckFigureReports(fixtures);
        CheckFigureCoordinates();
        CheckExistingAnnotations();
        CheckObjectStreams();
        CheckDanglingReferences();
        CheckFigureRefusals(fixtures);
        CheckFigureSnapshot();
        CheckFigureLimits();
    }

    /// <summary>Writes a converted report and an update of it, for the independent checks in report_conformance.py.</summary>
    private static void WriteFigureFixtures(string fixtures, string directory)
    {
        byte[] profile = File.ReadAllBytes(Path.Combine(fixtures, "report", "sRGB-v2-magic.icc"));
        byte[] carrier = Pages(fixtures);
        byte[] converted = Write(carrier, FigureConversionSet(), Conversion(profile));
        File.WriteAllBytes(Path.Combine(directory, "figures-original.pdf"), carrier);
        File.WriteAllBytes(Path.Combine(directory, "figures-converted.pdf"), converted);
        File.WriteAllBytes(Path.Combine(directory, "figures-registered.pdf"), Write(converted, FigureRegistrationSet(), Registration));
    }

    // The upper chart on page 1 shows two files, and pressure.csv belongs to a chart on each of two pages.
    private static PdfAttachmentRequest[] FigureConversionSet() =>
    [
        Request("flow.csv", 1) with { Figures = [new(1, Upper, "Flow"), new(1, Upper, "Flow")] },
        Request("pressure.csv") with { Figures = [new(2, Lower), new(1, Lower, "Prüfdruck 🙂"), new(1, Upper, "Flow")] },
        Request("method.txt")
    ];

    private static PdfAttachmentRequest[] FigureRegistrationSet() => [Request("late.csv", 3) with { Figures = [new(2, Upper, "Late")] }];

    private static void CheckFigureReports(string fixtures)
    {
        byte[] pages = Pages(fixtures);
        var options = Conversion("profile"u8.ToArray());
        byte[] converted = Write(pages, FigureConversionSet(), options);
        CheckRevision(pages, converted);
        Check(converted.AsSpan().SequenceEqual(Write(pages, FigureConversionSet(), options)), "Equal figures must give equal bytes.");
        CheckPages(converted, "flow.csv pressure.csv", "pressure.csv", "");
        string[] figures =
        [
            "1 [30 110 270 180] Flow: flow.csv pressure.csv", "1 [30 20 270 90] Prüfdruck 🙂: pressure.csv", "2 [30 20 270 90] -: pressure.csv"
        ];
        CheckFigures(converted, figures);
        Check(!Encoding.Latin1.GetString(converted).Contains("/Contents <", StringComparison.Ordinal),
            "A viewer can cover the page with a note for /Contents.");

        byte[] registered = Write(converted, FigureRegistrationSet(), Registration);
        CheckRevision(converted, registered);
        CheckPages(registered, "flow.csv pressure.csv", "pressure.csv late.csv", "late.csv");
        CheckFigures(registered, [figures[0], figures[1], "2 [30 110 270 180] Late: late.csv", figures[2]]);
        using var pdf = PdfDocument.Open(registered);
        Check(pdf.InspectPdfA3Carrier().Findings.Count == 0, "A report with figures must remain a suitable carrier.");
        Check(pdf.ListFigureAttachments().SelectMany(figure => figure.Attachments).All(file => file.Sources ==
            (Document | PdfAttachmentSources.Annotation)), "A figure's file must keep its document registration.");
    }

    /// <summary>The reader returns the requested area on rotated and cropped pages, also with inherited entries.</summary>
    private static void CheckFigureCoordinates()
    {
        // The visible area is 90 by 180 points, from (5, 10) to (95, 190).
        foreach (var (rotation, bounds, rectangle) in new[]
                 {
                     (0, new PdfPageBounds(5, 10, 35, 50), "10 20 40 60"), (90, new PdfPageBounds(10, 55, 50, 85), "10 20 40 60"),
                     (-180, new PdfPageBounds(55, 130, 85, 170), "10 20 40 60"), (270, new PdfPageBounds(130, 5, 170, 35), "10 20 40 60"),
                     (0, new PdfPageBounds(0, 0, 90, 180), "5 10 95 190"), (90, new PdfPageBounds(0, 0, 180, 90), "5 10 95 190"),
                     (0, new PdfPageBounds(0.1234564, -0.0000001, 90.0000004, 0.5), "5.123456 10 95 10.5")
                 })
        {
            string boxes = $"/MediaBox [0 0 100 200] /CropBox [5 11 0 R 95 190] /Rotate {rotation}";
            foreach (var (root, page) in new[] { ("/MediaBox [0 0 10 10]", boxes), (boxes, "/CropBox null") })
            {
                byte[] carrier = FigureCarrier(page, "", root: root);
                byte[] output = Write(carrier, [Request("new.csv") with { Figures = [new(1, bounds)] }]);
                CheckRevision(carrier, output);
                Check(Encoding.Latin1.GetString(output.AsSpan(carrier.Length)).Contains($"/Rect [{rectangle}]", StringComparison.Ordinal),
                    $"Expected {rectangle} at {rotation} degrees.");
                using var pdf = PdfDocument.Open(output);
                var actual = pdf.ListFigureAttachments().Single().Bounds;
                Check(Math.Abs(actual.Left - bounds.Left) < 0.000001 && Math.Abs(actual.Bottom - bounds.Bottom) < 0.000001 &&
                      Math.Abs(actual.Right - bounds.Right) < 0.000001 && Math.Abs(actual.Top - bounds.Top) < 0.000001,
                    $"Unexpected bounds at {rotation} degrees: {actual}");
            }
        }
    }

    private static void CheckExistingAnnotations()
    {
        // Pages 1 and 2 share an array. A new figure goes below the old icon and the link.
        byte[] carrier = FigureCarrier("/Annots 8 0 R", "/Annots 8 0 R");
        byte[] output = Write(carrier, [Request("new.csv") with { Figures = [new(1, new(1, 2, 3, 4))] }]);
        CheckRevision(carrier, output);
        CheckFigures(output, "1 [1 2 3 4] -: new.csv", "1 [10 10 20 20] Old: old.csv", "2 [10 10 20 20] Old: old.csv");
        string update = Encoding.Latin1.GetString(output.AsSpan(carrier.Length));
        Check(!update.Contains("\n4 0 obj", StringComparison.Ordinal) && !update.Contains("\n8 0 obj", StringComparison.Ordinal) &&
              update.Contains("\n[15 0 R 7 0 R 9 0 R]\n", StringComparison.Ordinal), "Expected a private copy of the shared array.");

        // Figures inside the old area go above it, in request order. The others go below everything.
        PdfFigure[] nested = [new(1, new(10, 10, 20, 20)), new(1, new(5, 5, 25, 25)), new(1, new(11, 11, 12, 12)), new(1, new(15, 15, 21, 18))];
        output = Write(carrier, [Request("new.csv") with { Figures = nested }]);
        Check(Encoding.Latin1.GetString(output).Contains("\n[16 0 R 18 0 R 7 0 R 15 0 R 17 0 R 9 0 R]\n", StringComparison.Ordinal),
            "Expected small areas above the ones that enclose them.");

        foreach (string empty in new[] { "", "/Annots null", "/Annots []", "/Annots 10 0 R" })
            CheckFigures(Write(FigureCarrier(empty, ""), [Request("new.csv") with { Figures = [new(1, new(1, 2, 3, 4))] }]), "1 [1 2 3 4] -: new.csv");

        // The signature check refuses every annotation it cannot read, on any page. Files can be damaged.
        foreach (string malformed in new[] { "/Annots 7 0 R", "/Annots [42]", "/Annots [11 0 R]" })
            Refuse<PdfException>(FigureCarrier("", malformed), [Request("new.csv") with { Figures = [new(1, new(1, 2, 3, 4))] }],
                null, PdfErrorCode.ProtectedDocument);
        foreach (string damaged in new[] { "/FS 8 0 R", "/FS (outside.csv)", "/AF 42", "/AF [42 10 0 R]", "/AF [<< /EF 42 >>]", "/AF 11 0 R", "/AF 6 0 R", "/Rect 42", "/Rect 6 0 R", "/Rect [1 2 3]" })
        {
            byte[] other = FigureCarrier($"/Annots [<< /Subtype /FileAttachment {damaged} >>]", "");
            CheckRevision(other, Write(other, [Request("new.csv") with { Figures = [new(1, new(1, 2, 3, 4))] }]));
        }
    }

    /// <summary>An archive can hold annotations and file specifications in two object streams. Read each stream once.</summary>
    private static void CheckObjectStreams()
    {
        const int count = 2000;
        string Stream(int first, string filler, Func<int, string> content)
        {
            var objects = Enumerable.Range(0, count).Select(i => content(i) + "\n").ToArray();
            int offset = 0;
            string header = string.Concat(objects.Select((text, i) =>
            {
                string entry = FormattableString.Invariant($"{first + i} {offset} ");
                offset += text.Length;
                return entry;
            }));
            string data = header + string.Concat(objects) + filler;
            return FormattableString.Invariant($"<< /Type /ObjStm /N {count} /First {header.Length} /Length {data.Length} >>\nstream\n{data}\nendstream");
        }

        // Objects 10 to 2009 are annotations, and 2010 to 4009 their file specifications.
        string padding = new(' ', 1 << 18);
        string annotations = string.Join(" ", Enumerable.Range(10, count).Select(i => $"{i} 0 R"));
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] /MediaBox [0 0 100 100] >>",
            $"<< /Type /Page /Parent 2 0 R /Annots [{annotations}] >>", TestPdfFile.Stream("content of old.csv"),
            Stream(10, padding, i => $"<< /Subtype /FileAttachment /Rect [1 1 2 2] /FS {2010 + i} 0 R >>"),
            Stream(2010, padding, _ => "<< /Type /Filespec /F (old.csv) /EF << /F 4 0 R >> >>")
        ];
        var pdf = new StringBuilder("%PDF-2.0\n%\u00e2\u00e3\u00cf\u00d3\n");
        var rows = new byte[4010][];
        for (int i = 0; i < rows.Length; i++) rows[i] = i < 10 ? new byte[7] : [2, 0, 0, 0, (byte)(i < 2010 ? 5 : 6), (byte)((i - 10) % count >> 8), (byte)((i - 10) % count)];
        void Offset(int number)
        {
            rows[number][0] = 1;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(rows[number].AsSpan(1), pdf.Length);
        }
        for (int i = 0; i < objects.Length; i++)
        {
            Offset(i + 1);
            pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int start = pdf.Length;
        Offset(7);
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"7 0 obj\n<< /Type /XRef /Size 4010 /Root 1 0 R /W [1 4 2] /ID [<abcd><abcd>] /Length {7 * rows.Length} >>\nstream\n");
        pdf.Append(Encoding.Latin1.GetString(rows.SelectMany(row => row).ToArray()));
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"\nendstream\nendobj\nstartxref\n{start}\n%%EOF\n");
        byte[] carrier = Encoding.Latin1.GetBytes(pdf.ToString());
        using var updated = PdfDocument.Open(Write(carrier, [Request("new.csv") with { Figures = [new(1, new(1, 2, 3, 4))] }]));
        Check(updated.ListFigureAttachments().Count == count + 1, "Expected every old annotation and the new figure.");
    }

    private static void CheckDanglingReferences()
    {
        // The revision allocates 12 for the payload and 13 for its Filespec.
        foreach (string dangling in new[] { "/Annots [<< /Subtype /FileAttachment /FS 13 0 R >>]",
                     "/Annots [<< /AF [13 0 R] >>]", "/Annots [<< /AF 13 0 R >>]", "/Annots [<< /AF [<< /EF << /F 12 0 R >> >>] >>]" })
            foreach (var (first, second) in new[] { (dangling, ""), ("", dangling) })
                Refuse<PdfException>(FigureCarrier(first, second), [Request("new.csv") with { Figures = [new(1, new(1, 2, 3, 4))] }], null, PdfErrorCode.MalformedPdf);
        byte[] outside = FigureCarrier("", "/Annots [<< /AF [50 0 R] >>]");
        CheckRevision(outside, Write(outside, [Request("new.csv") with { Figures = [new(1, new(1, 2, 3, 4))] }]));
    }

    private static void CheckFigureRefusals(string fixtures)
    {
        byte[] pages = Pages(fixtures);
        var options = Conversion("profile"u8.ToArray());
        foreach (var bounds in new PdfPageBounds[] { new(10, 10, 10, 20), new(10, 20, 20, 10), new(10, 10, 10.0000001, 20), new(double.NaN, 1, 2, 3),
                     new(1, 1, double.PositiveInfinity, 3), new(-1, 1, 2, 3), new(1, -1, 2, 3), new(1, 1, 300.1, 3), new(1, 1, 2, 200.1) })
        {
            var error = Refuse<ArgumentOutOfRangeException>(pages, [Request("first.csv"), Request("second.csv") with { Figures = [new(3, bounds)] }], options);
            Check(error.ParamName == "requests" && error.Message.Contains("\"second.csv\"", StringComparison.Ordinal) &&
                  error.Message.Contains("page 3", StringComparison.Ordinal), "Expected the file and page.");
        }
        // The offset of the visible page can round both edges of a tiny area to the same value.
        Refuse<ArgumentOutOfRangeException>(FigureCarrier("/CropBox [0.0000005 0 90 90]", ""),
            [Request("a.csv") with { Figures = [new(1, new(0.000001, 1, 0.000002, 3))] }]);
        foreach (int number in new[] { -1, 0, 4 })
            Refuse<ArgumentOutOfRangeException>(pages, [Request("a.csv") with { Figures = [new(number, Upper)] }], options);
        Refuse<ArgumentNullException>(pages, [Request("a.csv") with { Figures = null! }], options);
        Refuse<ArgumentNullException>(pages, [Request("a.csv") with { Figures = [null!] }], options);
        foreach (string title in new[] { "", " \n", "Flow \ud83d" })
            Check(Refuse<ArgumentException>(pages, [Request("a.csv") with { Figures = [new(1, Upper, title)] }], options).ParamName == "requests",
                "Expected the parameter name.");
        Refuse<PdfException>(pages, [Request("a.csv") with { Figures = [new(1, Upper, new string('x', 16_383))] }], options, PdfErrorCode.LimitExceeded);
        Refuse<ArgumentException>(pages, [Request("a.csv") with { Figures = [new(1, Upper, "Flow")] },
            Request("b.csv") with { Figures = [new(1, Upper, "Pressure")] }], options);
        Refuse<ArgumentException>(FigureCarrier("", ""), [Request("a.csv") with { Figures = [new(1, new(1, 2, 3, 4))], Relationship = null }]);
        Refuse<PdfException>(File.ReadAllBytes(Path.Combine(fixtures, "no-attachment.pdf")),
            [Request("a.csv") with { Figures = [new(1, Upper)] }], null, PdfErrorCode.UnsupportedFeature);
    }

    /// <summary>Reading the first file changes the caller's list. The second file must keep its figure.</summary>
    private static void CheckFigureSnapshot()
    {
        List<PdfFigure> selection = [new(1, new(1, 2, 3, 4))];
        using var content = new CallbackStream("x"u8.ToArray()) { OnRead = () => { selection.Clear(); selection.Add(new(2, new(1, 2, 3, 4))); } };
        var first = Request("a.csv") with { Content = content, ContentLength = 1 };
        CheckFigures(Write(FigureCarrier("", ""), [first, Request("b.csv") with { Figures = selection }]), "1 [1 2 3 4] -: b.csv");
        Check(selection.Single().PageNumber == 2, "The content callback should have changed the caller's list.");
    }

    private static void CheckFigureLimits()
    {
        // Ten pages share a list of 24,000 annotations, which leaves 10,000 visits for everything else.
        string kids = string.Join(" ", Enumerable.Range(5, 10).Select(i => $"{i} 0 R"));
        byte[] carrier = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", $"<< /Type /Pages /Count 10 /Kids [{kids}] /MediaBox [0 0 100 100] >>",
            "[" + string.Concat(Enumerable.Repeat("4 0 R ", 24_000)) + "]", "<< /Subtype /Link >>",
            .. Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /Annots 3 0 R >>", 10)
        ], "/ID [<abcd><abcd>]", "2.0");
        PdfAttachmentRequest[] Files(int count) =>
            [Request("new.csv") with { Figures = [.. Enumerable.Range(1, count).Select(i => new PdfFigure(1, new(0, 0, i / 100d, 1)))] }];
        // Each figure takes three visits. The page tree, the name tree and the file's three registrations take the other 15.
        var raised = new PdfOpenOptions { MaximumParsedValues = 4_000_000 };
        Refuse<PdfException>(carrier, Files(3329), null, PdfErrorCode.LimitExceeded, raised);
        using var pdf = PdfDocument.Open(carrier, options: raised);
        using var output = new MemoryStream();
        pdf.WriteWithAttachments(Files(3328), output);
        using var updated = PdfDocument.Open(output.ToArray(), options: raised);
        Check(updated.ListFigureAttachments().Count == 3328, "The reader must list every figure that the writer accepts.");
        Refuse<PdfException>(carrier, [Request("new.csv") with { Figures = [.. Enumerable.Range(1, 250_001).Select(i => new PdfFigure(1, new(0, 0, i, 1)))] }],
            null, PdfErrorCode.LimitExceeded);
    }

    private static byte[] FigureCarrier(string first, string second, string root = "/MediaBox [0 0 100 100]") => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R >>",
        $"<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] {root} >>",
        $"<< /Type /Page /Parent 2 0 R {first} >>",
        $"<< /Type /Page /Parent 2 0 R {second} >>",
        "<< /Type /Filespec /F (old.csv) /EF << /F 6 0 R >> >>",
        TestPdfFile.Stream("content of old.csv"),
        "<< /Subtype /FileAttachment /Rect [10 10 20 20] /Contents (Old) /FS 5 0 R >>",
        "[7 0 R 9 0 R]", "<< /Subtype /Link /Rect [1 1 2 2] >>", "null", "10"
    ], "/ID [<abcd><abcd>]", "2.0");

    private static void CheckFigures(byte[] bytes, params string[] expected)
    {
        using var pdf = PdfDocument.Open(bytes);
        var figures = pdf.ListFigureAttachments().Select(figure => FormattableString.Invariant(
            $"{figure.PageNumber} [{figure.Bounds.Left} {figure.Bounds.Bottom} {figure.Bounds.Right} {figure.Bounds.Top}] {figure.Title ?? "-"}: ") +
            string.Join(" ", figure.Attachments.Select(file => file.DisplayName))).ToArray();
        Check(figures.SequenceEqual(expected), $"Unexpected figures: {string.Join(" | ", figures)}");
        foreach (var file in pdf.ListFigureAttachments().SelectMany(figure => figure.Attachments))
            Check(Encoding.UTF8.GetString(pdf.ReadAttachment(file.Handle).Span) == "content of " + file.DisplayName, "Unexpected contents.");
    }
}
