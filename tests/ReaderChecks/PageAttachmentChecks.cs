using Blattkern;

internal static class PageAttachmentChecks
{
    private const string Direct = "<< /Type /Filespec /F (direct.csv) /EF << /F 10 0 R >> >>";
    private const PdfAttachmentSources Tree = PdfAttachmentSources.EmbeddedFiles, Catalog = PdfAttachmentSources.CatalogAf,
        Page = PdfAttachmentSources.PageAf;

    internal static void Run(string fixtures)
    {
        // Object 6 is in the name tree, 7 in the catalog /AF and 8 only on pages. 9 has no embedded data.
        byte[] carrier = Carrier($"/AF [8 0 R {Direct} 9 0 R 6 0 R 8 0 R]", "/AF 11 0 R", "");
        using var pdf = PdfDocument.Open(carrier);
        var pages = pdf.ListPageAttachments();
        CheckPages(pages, "page.csv direct.csv tree.csv", "catalog.csv tree.csv", "");
        var document = pdf.ListAttachments();
        var shared = pages[0].Attachments[2];
        var catalog = pages[1].Attachments[0];
        Check(document.Count == 2 && document[0].Handle == shared.Handle && document[1].Handle == catalog.Handle &&
              pages[1].Attachments[1].Handle == shared.Handle, "A shared file must have one handle.");
        Check(document[0].Sources == Tree && document[1].Sources == Catalog && shared.Sources == (Tree | Page) &&
              catalog.Sources == (Catalog | Page) && pages[0].Attachments[0].Sources == Page, "Unexpected sources.");
        Check(shared.NameTreeKeys is [{ Text: "key" }] && pdf.ListFileSpecifications().Count == 2 &&
              pdf.ListFileSpecifications()[0].Handle == shared.Handle, "Unexpected keys or document-level files.");
        Check(ReferenceEquals(pages, pdf.ListPageAttachments()), "Repeated listings must return the same handles.");
        Check(Read(pdf, pages[0].Attachments[0]) == "page" && Read(pdf, pages[0].Attachments[1]) == "data" &&
              Read(pdf, shared) == "tree" && Read(pdf, catalog) == "data", "Unexpected page file contents.");

        // The order of the two listings does not matter, and other documents reject the handle.
        using (var reversed = PdfDocument.Open(carrier))
        {
            Check(reversed.ListAttachments()[0].Handle == reversed.ListPageAttachments()[0].Attachments[2].Handle, "Unstable handle.");
            try { reversed.ReadAttachment(shared.Handle); throw new InvalidDataException("Accepted a foreign handle."); }
            catch (ArgumentException) { }
            try { reversed.ListPageAttachments(new CancellationToken(true)); throw new InvalidDataException("Ignored cancellation."); }
            catch (OperationCanceledException) { }
        }

        using (var nulls = PdfDocument.Open(Carrier("/AF null", "/AF 12 0 R", "/AF []")))
            CheckPages(nulls.ListPageAttachments(), "", "", "");

        foreach (string malformed in new[] { "/AF 6 0 R", "/AF 10 0 R", "/AF (text)", "/AF [42]", "/AF [null]", "/AF [[8 0 R]]",
                     "/AF [99 0 R]", "/AF 99 0 R", "/AF [10 0 R]", "/AF [<< /Type /Filespec /F (a) /EF 42 >>]" })
        {
            using var broken = PdfDocument.Open(Carrier("", malformed, ""));
            Reject(() => broken.ListPageAttachments(), PdfErrorCode.MalformedPdf);
            Check(broken.ListAttachments().Count == 2, "Listing document-level files must not visit pages.");
        }
        foreach (string kids in new[] { "[3 0 R 3 0 R]", "[2 0 R]", "[42]", "[1 0 R]", "null" })
        {
            using var broken = PdfDocument.Open(Carrier("", "", "", kids));
            Reject(() => broken.ListPageAttachments(), PdfErrorCode.MalformedPdf);
        }

        CheckSameNames();
        CheckTree();
        CheckLimits();
        CheckUpdate(carrier);
        CheckIndependentFile(File.ReadAllBytes(Path.Combine(fixtures, "corpus", "files", "pdfbox-page-files.pdf")));
    }

    /// <summary>Two files may share a name. Only the handle identifies them, also after an update.</summary>
    private static void CheckSameNames()
    {
        byte[] carrier = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /AF [5 0 R 6 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /AF [6 0 R 5 0 R] >>",
            "<< /Type /Filespec /F (run.csv) /EF << /F 7 0 R >> >>",
            "<< /Type /Filespec /F (run.csv) /EF << /F 8 0 R >> >>",
            TestPdfFile.Stream("first"), TestPdfFile.Stream("second")
        ], "/ID [<abcd><abcd>]", "1.7");
        using var pdf = PdfDocument.Open(carrier);
        using var output = new MemoryStream();
        using var content = new MemoryStream("new"u8.ToArray());
        pdf.WriteWithAttachment(new PdfAttachmentRequest("new.csv", "text/csv", content, 3), output);
        using var updated = PdfDocument.Open(output.ToArray());
        foreach (var document in new[] { pdf, updated })
        {
            var pages = document.ListPageAttachments();
            CheckPages(pages, "run.csv run.csv", "run.csv run.csv");
            var (one, two) = (pages[0].Attachments, pages[1].Attachments);
            Check(one[0].Handle != one[1].Handle && one[0].Handle == two[1].Handle && one[1].Handle == two[0].Handle,
                "Files with the same name must keep their own handles.");
            Check(Read(document, one[0]) == "first" && Read(document, one[1]) == "second", "Unexpected contents.");
        }
    }

    /// <summary>Nested nodes keep page order, and their /AF is not inherited.</summary>
    private static void CheckTree()
    {
        using var pdf = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 3 /Kids [3 0 R 6 0 R] /AF [7 0 R] >>",
            "<< /Type /Pages /Parent 2 0 R /Count 2 /Kids [4 0 R 5 0 R] /AF [42] >>",
            "<< /Type /Page /Parent 3 0 R >>",
            "<< /Type /Page /Parent 3 0 R /AF [7 0 R] >>",
            "<< /Type /Page /Parent 2 0 R >>",
            "<< /Type /Filespec /F (page.csv) /EF << /F 8 0 R >> >>",
            TestPdfFile.Stream("page")
        ], version: "1.7"));
        CheckPages(pdf.ListPageAttachments(), "", "page.csv", "");
        Check(pdf.ListAttachments().Count == 0, "A page file must not appear at document level.");
    }

    private static void CheckLimits()
    {
        var raised = new PdfOpenOptions { MaximumParsedValues = 10_000_000 };
        // Five pages share an array of 50,000 references, so the entries and six page tree nodes exceed 250,000 visits.
        string files = string.Join(" ", Enumerable.Repeat("8 0 R", 50_000));
        foreach (var (pages, accepted) in new[] { (4, true), (5, false) })
        {
            using var pdf = PdfDocument.Open(TestPdfFile.Build([
                "<< /Type /Catalog /Pages 2 0 R >>",
                $"<< /Type /Pages /Count {pages} /Kids [{string.Join(" ", Enumerable.Range(10, pages).Select(n => $"{n} 0 R"))}] >>",
                "null", "null", "null", "null", $"[{files}]",
                "<< /Type /Filespec /F (page.csv) /EF << /F 9 0 R >> >>",
                TestPdfFile.Stream("page"),
                .. Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /AF 7 0 R >>", pages)
            ], version: "1.7"), options: raised);
            if (accepted) CheckPages(pdf.ListPageAttachments(), [.. Enumerable.Repeat("page.csv", pages)]);
            else Reject(() => pdf.ListPageAttachments(), PdfErrorCode.LimitExceeded);
        }

        // The root is level zero, as in ReadPageEvidence.
        foreach (int levels in new[] { 64, 65 })
        {
            using var pdf = PdfDocument.Open(TestPdfFile.Build([
                "<< /Type /Catalog /Pages 2 0 R >>",
                .. Enumerable.Range(3, levels).Select(n => $"<< /Type /Pages /Count 1 /Kids [{n} 0 R] >>"),
                "<< /Type /Page /MediaBox [0 0 100 100] >>"
            ], version: "1.7"), options: raised);
            if (levels == 64) Check(pdf.ListPageAttachments().Count == pdf.ReadPageEvidence().Count, "Unexpected page count.");
            else
            {
                Reject(() => pdf.ListPageAttachments(), PdfErrorCode.LimitExceeded);
                Reject(() => pdf.ReadPageEvidence(), PdfErrorCode.LimitExceeded);
            }
        }

        using var small = PdfDocument.Open(Carrier("/AF 11 0 R", "", ""), options: new PdfOpenOptions { MaximumParsedValues = 45 });
        Check(small.ListAttachments().Count == 2, "Document-level files must fit the small budget.");
        Reject(() => small.ListPageAttachments(), PdfErrorCode.LimitExceeded);
    }

    private static void CheckUpdate(byte[] carrier)
    {
        using var pdf = PdfDocument.Open(carrier);
        using var output = new MemoryStream();
        using var content = new MemoryStream("new"u8.ToArray());
        pdf.WriteWithAttachment(new PdfAttachmentRequest("new.csv", "text/csv", content, 3), output);
        using var updated = PdfDocument.Open(output.ToArray());
        CheckPages(updated.ListPageAttachments(), "page.csv direct.csv tree.csv", "catalog.csv tree.csv", "");
        Check(updated.ListAttachments().Count == 3, "Expected the appended file.");
    }

    /// <summary>Apache PDFBox wrote this file with object streams. The program is in fixtures/corpus/PRODUCERS.md.</summary>
    private static void CheckIndependentFile(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        var pages = pdf.ListPageAttachments();
        CheckPages(pages, "flow.csv method.txt", "", "pressure.csv method.txt");
        Check(pdf.ListAttachments().Select(file => file.Handle).SequenceEqual([pages[0].Attachments[1].Handle]) &&
              pages[0].Attachments[1].Handle == pages[2].Attachments[1].Handle, "Expected one handle for the shared file.");
        Check(Read(pdf, pages[0].Attachments[0]) == "time,flow\n0,1.000\n" &&
              Read(pdf, pages[2].Attachments[0]) == "time,pressure\n0,2.500\n" &&
              Read(pdf, pages[2].Attachments[1]) == "Synthetic method.\n", "Unexpected file contents.");
    }

    private static byte[] Carrier(string first, string second, string third, string kids = "[3 0 R 4 0 R 5 0 R]") => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(key) 6 0 R] >> >> /AF [7 0 R] >>",
        $"<< /Type /Pages /Count 3 /Kids {kids} >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] {first} >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] {second} >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] {third} >>",
        "<< /Type /Filespec /F (tree.csv) /EF << /F 13 0 R >> >>",
        "<< /Type /Filespec /F (catalog.csv) /EF << /F 10 0 R >> >>",
        "<< /Type /Filespec /F (page.csv) /EF << /F 14 0 R >> >>",
        "<< /Type /Filespec /F (outside.csv) >>",
        TestPdfFile.Stream("data"), "[7 0 R 6 0 R]", "null", TestPdfFile.Stream("tree"), TestPdfFile.Stream("page")
    ], "/ID [<abcd><abcd>]", "1.7");

    private static void CheckPages(IReadOnlyList<PdfPageAttachments> pages, params string[] expected)
    {
        if (!pages.Select(page => string.Join(" ", page.Attachments.Select(file => file.DisplayName))).SequenceEqual(expected) ||
            !pages.Select(page => page.Number).SequenceEqual(Enumerable.Range(1, expected.Length)))
            throw new InvalidDataException("Unexpected files, order or page numbers.");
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
