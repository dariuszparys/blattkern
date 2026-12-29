using Blattkern;

/// <summary>Files that annotations link to an area of a page.</summary>
internal static class FigureAttachmentChecks
{
    private const string Box = "/Rect [10 20 40 60]";

    internal static void Run()
    {
        CheckLinks();
        CheckCoordinates();
        CheckDamage();
        CheckLimits();
        CheckUpdate();
    }

    private static void CheckLinks()
    {
        // 6 is in the name tree, 7 only in annotations and 8 has no embedded data.
        using var pdf = PdfDocument.Open(Carrier("""
            /AF [6 0 R] /Annots [
            << /Subtype /FileAttachment /Rect [40 60 10 20] /FS 7 0 R /AF [6 0 R 7 0 R 6 0 R] /Subj (Flow) >>
            << /Subtype /Link /Rect [1 2 3 4] /AF [6 0 R] /Contents (Pressure) /Subj (Other) >>
            << /Subtype /Square /Rect [1 2 3 4] >> null 12 0 R
            << /Subtype /FileAttachment /Rect [1 2 3 4] /FS (outside.csv) >>
            << /Subtype /FileAttachment /Rect [1 2 3 4] /FS 8 0 R >>
            << /Subtype /Movie /Rect [1 2 3 4] /FS 7 0 R >> ]
            """, "/Annots 11 0 R"));
        var figures = pdf.ListFigureAttachments();
        CheckFigures(figures, "1 Flow: only.csv tree.csv", "1 Pressure: tree.csv", "2 -: direct.csv only.csv");
        Check(figures[0].Bounds == new PdfPageBounds(10, 20, 40, 60), "Unexpected or unordered bounds.");
        Check(ReferenceEquals(figures, pdf.ListFigureAttachments()), "Repeated listings must return the same handles.");

        var tree = pdf.ListAttachments().Single();
        var only = figures[0].Attachments[0];
        Check(figures[0].Attachments[1].Handle == tree.Handle && figures[1].Attachments[0].Handle == tree.Handle &&
              pdf.ListPageAttachments()[0].Attachments[0].Handle == tree.Handle && figures[2].Attachments[1].Handle == only.Handle,
            "A shared file must have one handle.");
        Check(figures[0].Attachments[1].Sources == (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.Annotation) &&
              only.Sources == PdfAttachmentSources.Annotation && tree.Sources == PdfAttachmentSources.EmbeddedFiles, "Unexpected sources.");
        Check(Read(pdf, only) == "only" && Read(pdf, tree) == "tree" && Read(pdf, figures[2].Attachments[0]) == "only", "Unexpected contents.");
        try { pdf.ListFigureAttachments(new CancellationToken(true)); }
        catch (OperationCanceledException)
        {
            using var other = PdfDocument.Open(Carrier("", ""));
            Check(other.ListFigureAttachments().Count == 0, "Expected no figures.");
            return;
        }
        throw new InvalidDataException("Ignored cancellation.");
    }

    /// <summary>Bounds use the coordinates of ReadPageEvidence on rotated and cropped pages, also with inherited entries.</summary>
    private static void CheckCoordinates()
    {
        foreach (var (rotation, expected) in new[]
                 {
                     (0, new PdfPageBounds(5, 10, 35, 50)), (90, new PdfPageBounds(10, 55, 50, 85)),
                     (180, new PdfPageBounds(55, 130, 85, 170)), (270, new PdfPageBounds(130, 5, 170, 35))
                 })
        {
            // The visible area is 90 by 180 points, from (5, 10) to (95, 190).
            string boxes = $"/MediaBox [0 0 100 200] /CropBox [5 13 0 R 95 190] /Rotate {rotation}";
            string figure = $"/Annots [<< /Subtype /Link {Box} /AF [6 0 R] >>]";
            // Both have an indirect number in /CropBox. The second one inherits its boxes and has one in /Rect.
            foreach (byte[] carrier in new[] { Carrier($"{figure} {boxes}", ""), Carrier($"{figure.Replace("[10", "[13 0 R")} /CropBox null /Rotate 12 0 R", "", boxes) })
            {
                using var pdf = PdfDocument.Open(carrier);
                Check(pdf.ListFigureAttachments().Single().Bounds == expected, $"Unexpected bounds at {rotation} degrees.");
                var page = pdf.ReadPageEvidence()[0];
                Check(page.Error is null && page.Rotation == rotation && expected.Right <= page.CropBox.Right &&
                      expected.Top <= page.CropBox.Top, "Bounds and page evidence disagree.");
            }
        }
    }

    private static void CheckDamage()
    {
        foreach (string malformed in new[]
                 {
                     "/Annots 6 0 R", "/Annots [42]", "/Annots [10 0 R]", "/Annots (text)",
                     $"/Annots [<< {Box} /AF 6 0 R >>]", $"/Annots [<< {Box} /AF [42] >>]", $"/Annots [<< {Box} /AF [99 0 R] >>]",
                     $"/Annots [<< {Box} /Subtype /FileAttachment /FS 42 >>]", "/Annots [<< /AF [6 0 R] >>]",
                     "/Annots [<< /Rect [1 2 3] /AF [6 0 R] >>]", "/Annots [<< /Rect [1 2 3 /A] /AF [6 0 R] >>]",
                     "/Annots [<< /Rect [1 2 3 99 0 R] /AF [6 0 R] >>]",
                     $"/Rotate 45 /Annots [<< {Box} /AF [6 0 R] >>]", $"/MediaBox (none) /Annots [<< {Box} /AF [6 0 R] >>]"
                 })
        {
            using var broken = PdfDocument.Open(Carrier("", malformed));
            Reject(() => broken.ListFigureAttachments(), PdfErrorCode.MalformedPdf);
            Check(broken.ListPageAttachments().Count == 2, "Damaged annotations must not hide page files.");
        }

        // Damage that no figure depends on does not matter. An unreadable title is missing, like an unreadable description.
        // The first page also has a file outside the PDF and a reference to a deleted annotation.
        using var unrelated = PdfDocument.Open(Carrier(
            "/AF 42 /Rotate 45 /Annots [<< /Rect (none) /AF null >> << /Subtype /FileAttachment /FS 8 0 R >> 99 0 R 5 7 R << /Subtype /FileAttachment /FS 14 0 R >>]",
            $"/Annots [<< {Box} /AF [6 0 R] /Contents 42 >> << {Box} /AF [6 0 R] /Contents ( ) /Subj (Flow) >> << {Box} /AF [6 0 R] /Subj () >>]"));
        using var deleted = PdfDocument.Open(Carrier("/Annots 99 0 R", $"/Annots [<< {Box} /AF [6 0 R] >>]"));
        CheckFigures(deleted.ListFigureAttachments(), "2 -: tree.csv");
        CheckFigures(unrelated.ListFigureAttachments(), "2 -: tree.csv", "2 Flow: tree.csv", "2 -: tree.csv");
    }

    private static void CheckLimits()
    {
        // Five pages share an array, so the walk visits it five times in addition to the six page tree nodes.
        foreach (var (count, accepted) in new[] { (49_998, true), (49_999, false) })
        {
            using var pdf = PdfDocument.Open(TestPdfFile.Build([
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Count 5 /Kids [4 0 R 5 0 R 6 0 R 7 0 R 8 0 R] >>",
                $"[{string.Join(' ', Enumerable.Repeat("null", count))}]",
                .. Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /Annots 3 0 R >>", 5)
            ], version: "1.7"), options: new PdfOpenOptions { MaximumParsedValues = 10_000_000 });
            if (accepted) Check(pdf.ListFigureAttachments().Count == 0, "Expected no figures.");
            else Reject(() => pdf.ListFigureAttachments(), PdfErrorCode.LimitExceeded);
        }
    }

    private static void CheckUpdate()
    {
        using var pdf = PdfDocument.Open(Carrier($"/Annots [<< {Box} /Subj (Flow) /AF [7 0 R] >>]", ""));
        using var output = new MemoryStream();
        using var content = new MemoryStream("new"u8.ToArray());
        pdf.WriteWithAttachment(new PdfAttachmentRequest("new.csv", "text/csv", content, 3), output);
        using var updated = PdfDocument.Open(output.ToArray());
        CheckFigures(updated.ListFigureAttachments(), "1 Flow: only.csv");
    }

    private static byte[] Carrier(string first, string second, string inherited = "/MediaBox [0 0 100 100]") => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(key) 6 0 R] >> >> >>",
        $"<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] {inherited} >>",
        $"<< /Type /Page /Parent 2 0 R {first} >>",
        $"<< /Type /Page /Parent 2 0 R {second} >>",
        "null",
        "<< /Type /Filespec /F (tree.csv) /EF << /F 9 0 R >> >>",
        "<< /Type /Filespec /F (only.csv) /EF << /F 10 0 R >> >>",
        "<< /Type /Filespec /F (outside.csv) >>",
        TestPdfFile.Stream("tree"), TestPdfFile.Stream("only"),
        $"[<< /Subtype /FileAttachment {Box} /FS << /Type /Filespec /F (direct.csv) /EF << /F 10 0 R >> >> /AF [7 0 R] >>]",
        "null", "10", "(outside.csv)"
    ], "/ID [<abcd><abcd>]", "1.7");

    private static void CheckFigures(IReadOnlyList<PdfFigureAttachments> figures, params string[] expected)
    {
        var actual = figures.Select(figure =>
            $"{figure.PageNumber} {figure.Title ?? "-"}: {string.Join(' ', figure.Attachments.Select(file => file.DisplayName))}");
        Check(actual.SequenceEqual(expected), $"Unexpected figures: {string.Join(", ", actual)}");
    }

    private static string Read(PdfDocument pdf, PdfAttachment file) =>
        System.Text.Encoding.ASCII.GetString(pdf.ReadAttachment(file.Handle).Span);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static void Reject(Action action, PdfErrorCode expected)
    {
        try { action(); }
        catch (PdfException error) when (error.Code == expected) { return; }
        throw new InvalidDataException($"Expected {expected}.");
    }
}
