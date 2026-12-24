using System.Text;
using Blattkern;

/// <summary>Files that the writer adds to the /AF arrays of pages.</summary>
internal static class PageLinkChecks
{
    private const PdfAttachmentSources Document = PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf;
    private static readonly PdfWriteOptions Registration = new() { IsPdfA3 = true };

    internal static void Run(string fixtures)
    {
        CheckArchivalLinks(fixtures);
        CheckExistingArrays();
        CheckMalformedArrays();
        CheckManyLinks();
        CheckDiscoveryLimit();
        CheckInheritedResources();
        CheckIndependentFile(File.ReadAllBytes(Path.Combine(fixtures, "corpus", "files", "pdfbox-page-files.pdf")));
        CheckPageNumbers(fixtures);
        CheckCarriers(fixtures);
    }

    /// <summary>Writes a converted report and an update of it, for the independent checks in report_conformance.py.</summary>
    internal static void WriteFixtures(string fixtures, string directory)
    {
        byte[] profile = File.ReadAllBytes(Path.Combine(fixtures, "report", "sRGB-v2-magic.icc"));
        byte[] converted = Write(Pages(fixtures), ConversionSet(), Conversion(profile));
        File.WriteAllBytes(Path.Combine(directory, "links-converted.pdf"), converted);
        File.WriteAllBytes(Path.Combine(directory, "links-registered.pdf"), Write(converted, RegistrationSet(), Registration));
    }

    // Page 2 gets two files, one file is on two pages and one belongs to the whole report.
    private static PdfAttachmentRequest[] ConversionSet() =>
        [Request("flow.csv", 1), Request("pressure.csv", 3, 2, 3), Request("method.txt"), Request("notes.txt", 2)];

    private static PdfAttachmentRequest[] RegistrationSet() => [Request("late.csv", 3, 1), Request("more.csv", 1)];

    private static void CheckArchivalLinks(string fixtures)
    {
        byte[] pages = Pages(fixtures);
        var generated = Conversion("profile"u8.ToArray());
        var supplied = new PdfWriteOptions
        {
            Conversion = generated.Conversion! with { Metadata = null }, ReplacementXmp = "<custom/>"u8.ToArray()
        };
        foreach (var options in new[] { generated, supplied })
        {
            byte[] converted = Write(pages, ConversionSet(), options);
            CheckRevision(pages, converted);
            Check(converted.AsSpan().SequenceEqual(Write(pages, ConversionSet(), options)), "Equal links must give equal bytes.");
            CheckPages(converted, "flow.csv", "pressure.csv notes.txt", "pressure.csv");
            CheckDocument(converted, "flow.csv", "pressure.csv", "method.txt", "notes.txt");

            byte[] registered = Write(converted, RegistrationSet(), Registration);
            CheckRevision(converted, registered);
            CheckPages(registered, "flow.csv late.csv more.csv", "pressure.csv notes.txt", "pressure.csv late.csv");
            CheckDocument(registered, "flow.csv", "pressure.csv", "method.txt", "notes.txt", "late.csv", "more.csv");

            // A later update without links leaves the pages alone.
            CheckPages(Write(registered, [Request("last.txt")], Registration),
                "flow.csv late.csv more.csv", "pressure.csv notes.txt", "pressure.csv late.csv");
        }

        using var pdf = PdfDocument.Open(pages);
        using var single = new MemoryStream();
        pdf.WriteWithAttachment(Request("flow.csv", 2), single, generated);
        CheckPages(single.ToArray(), "", "flow.csv", "");
    }

    private static void CheckExistingArrays()
    {
        const string direct = "<< /Type /Filespec /F (direct.csv) /EF << /F 8 0 R >> >>";
        // Pages 1 and 2 share an indirect array. A repeated or external entry stays in place.
        byte[] carrier = Carrier("/AF 9 0 R", "/AF 9 0 R", $"/AF [7 0 R {direct} 6 0 R 7 0 R]");
        byte[] output = Write(carrier, [Request("new.csv", 1, 3, 1)]);
        CheckRevision(carrier, output);
        CheckPages(output, "old.csv new.csv", "old.csv", "old.csv direct.csv new.csv");
        string update = Encoding.Latin1.GetString(output.AsSpan(carrier.Length));
        Check(!update.Contains("\n4 0 obj", StringComparison.Ordinal) && !update.Contains("\n9 0 obj", StringComparison.Ordinal),
            "A shared array and an unlinked page must keep their definitions.");
        Check(update.Contains("\n[7 0 R 12 0 R]\n", StringComparison.Ordinal), "A repeated page number must add one reference.");
        Check(update.Contains("/AF [7 0 R <<", StringComparison.Ordinal) && update.Contains(">> 6 0 R 7 0 R 12 0 R]", StringComparison.Ordinal),
            "Existing entries must keep their order.");

        foreach (string empty in new[] { "", "/AF null", "/AF 10 0 R", "/AF []" })
            CheckPages(Write(Carrier(empty, "", ""), [Request("new.csv", 1)]), "new.csv", "", "");

        byte[] shared = Carrier("/AF 9 0 R", "/AF 9 0 R", "", catalog: "/AF 9 0 R");
        byte[] linked = Write(shared, [Request("new.csv", 1), Request("document.csv")]);
        CheckPages(linked, "old.csv new.csv", "old.csv", "");
        CheckDocument(linked, "old.csv", "new.csv", "document.csv");
    }

    private static void CheckMalformedArrays()
    {
        foreach (string malformed in new[] { "/AF 7 0 R", "/AF 8 0 R", "/AF (text)", "/AF [42]", "/AF [null]", "/AF [99 0 R]", "/AF [8 0 R]" })
        {
            byte[] carrier = Carrier("", malformed, "");
            Refuse<PdfException>(carrier, [Request("new.csv", 1), Request("other.csv", 2)], null, PdfErrorCode.MalformedPdf);
            CheckRevision(carrier, Write(carrier, [Request("new.csv", 1)]));
        }
        // Seeing a bad entry on an untouched page must not hide it on a later linked page.
        Refuse<PdfException>(Carrier("/AF 7 0 R", "/AF 7 0 R", ""), [Request("new.csv", 2)], null, PdfErrorCode.MalformedPdf);
        Refuse<PdfException>(Carrier("/AF 10 0 R", "", "", catalog: "/AF 10 0 R"), [Request("new.csv", 1)], null, PdfErrorCode.MalformedPdf);
        // Archival modes need indirect Filespecs, as in the catalog.
        byte[] direct = Carrier("/AF [<< /Type /Filespec /F (direct.csv) /EF << /F 8 0 R >> >>]", "", "", "1.7");
        Refuse<PdfException>(direct, [Request("new.csv", 1)], Registration, PdfErrorCode.MalformedPdf);
    }

    private static void CheckManyLinks()
    {
        int[] pages = Enumerable.Range(1, 250).ToArray();
        var builder = new PdfDocumentBuilder();
        foreach (int _ in pages) builder.AddPage(100, 100);
        byte[] carrier = builder.Finish();
        var options = Conversion("profile"u8.ToArray());
        PdfAttachmentRequest[] Files(int count) => [.. Enumerable.Range(1, count).Select(i => Request($"file{i}.csv", pages))];
        // 992 files on 250 pages need 250,236 visits including the two document registrations.
        Refuse<PdfException>(carrier, Files(992), options, PdfErrorCode.LimitExceeded);

        // All pages refer to the same 100 Filespecs. Parsing each one per page exhausts the budget.
        var files = Files(100);
        byte[] report = Write(carrier, files, options);
        byte[] updated = Write(report, [Request("more.csv", pages)], Registration);
        CheckRevision(report, updated);
        using var pdf = PdfDocument.Open(updated);
        var listed = pdf.ListPageAttachments();
        var names = files.Select(file => file.FileName).Append("more.csv").ToArray();
        Check(listed.Count == pages.Length && listed.All(page => page.Attachments.Select(file => file.DisplayName).SequenceEqual(names)),
            "The default parser budget must cover an update of shared page files.");
    }

    private static void CheckDiscoveryLimit()
    {
        // Ten pages share an array. Discovery visits every entry, even on untouched pages.
        // 249,980 old links + 12 page nodes + 2 name-tree nodes + 2 keys + 2 catalog entries
        // leave exactly two visits for new links. Conversion flattens the tree, freeing one more.
        string kids = string.Join(" ", Enumerable.Range(8, 10).Select(i => $"{i} 0 R"));
        byte[] carrier = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Kids [4 0 R] >> >> /AF [5 0 R] >>",
            "<< /Type /Pages /Count 10 /Kids [3 0 R] >>",
            $"<< /Type /Pages /Parent 2 0 R /Count 10 /Kids [{kids}] >>",
            "<< /Names [(old.csv) 5 0 R] /Limits [(old.csv) (old.csv)] >>",
            "<< /Type /Filespec /F (old.csv) /EF << /F 6 0 R >> >>",
            TestPdfFile.Stream("content of old.csv"),
            "[" + string.Concat(Enumerable.Repeat("5 0 R ", 24_998)) + "]",
            .. Enumerable.Repeat("<< /Type /Page /Parent 3 0 R /MediaBox [0 0 100 100] /Resources << >> /AF 7 0 R >>", 10)
        ], "/ID [<abcd><abcd>]", "1.7");
        var conversion = new PdfWriteOptions
        {
            Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()), ReplacementXmp = "<custom/>"u8.ToArray()
        };
        var raised = new PdfOpenOptions { MaximumParsedValues = 2_000_000 };
        foreach (var (options, count) in new[] { (Registration, 2), (conversion, 3) })
        {
            int[] pages = [1, .. Enumerable.Range(1, count)];
            Refuse<PdfException>(carrier, [Request("new.csv", [.. pages, count + 1])], options, PdfErrorCode.LimitExceeded, raised);
            byte[] updated = Write(carrier, [Request("new.csv", pages)], options);
            using var pdf = PdfDocument.Open(updated, options: raised);
            var listed = pdf.ListPageAttachments();
            Check(listed.Count == 10 && listed.All(page => page.Attachments.Count == (page.Number <= count ? 2 : 1)),
                "The reader must list every page at exactly the discovery limit.");
        }
        // A document-only update need not walk page associations, even above the limit.
        CheckRevision(carrier, Write(carrier, [Request("a.csv"), Request("b.csv"), Request("c.csv")], Registration));
    }

    /// <summary>One page revision carries both the resources that PDF/A-3 requires and the link.</summary>
    private static void CheckInheritedResources()
    {
        byte[] carrier = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R 6 0 R] /Resources << /ProcSet [/PDF] >> >>",
            "<< /Type /Pages /Parent 2 0 R /Count 1 /Kids [4 0 R] /AF [42] >>",
            "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 100 100] /Contents 5 0 R >>",
            TestPdfFile.Stream("q Q"),
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 5 0 R >>"
        ], "/ID [<abcd><abcd>]", "1.7");
        foreach (var options in new[] { Registration, Conversion("profile"u8.ToArray()) })
        {
            byte[] output = Write(carrier, [Request("new.csv", 2)], options);
            CheckRevision(carrier, output);
            CheckPages(output, "", "new.csv");
            string update = Encoding.Latin1.GetString(output.AsSpan(carrier.Length));
            foreach (int page in new[] { 4, 6 })
            {
                string text = update[update.IndexOf($"\n{page} 0 obj", StringComparison.Ordinal)..];
                text = text[..text.IndexOf("endobj", StringComparison.Ordinal)];
                Check(text.Contains("/Resources 7 0 R", StringComparison.Ordinal) &&
                      text.Contains("/AF [", StringComparison.Ordinal) == (page == 6), "Expected resources on both pages and one link.");
            }
        }
    }

    /// <summary>PDFBox stores these pages in object streams. Two of its files belong to pages only.</summary>
    private static void CheckIndependentFile(byte[] carrier)
    {
        byte[] output = Write(carrier, [Request("new.csv", 2, 3)], Conversion("profile"u8.ToArray()));
        CheckRevision(carrier, output);
        CheckPages(output, "flow.csv method.txt", "new.csv", "pressure.csv method.txt new.csv");
        CheckDocument(output, "flow.csv", "pressure.csv", "method.txt", "new.csv");
        Refuse<PdfException>(carrier, [Request("new.csv", 2)], null, PdfErrorCode.UnsupportedFeature);
    }

    private static void CheckPageNumbers(string fixtures)
    {
        byte[] pages = Pages(fixtures);
        var options = Conversion("profile"u8.ToArray());
        foreach (int number in new[] { int.MinValue, -1, 0, 4, int.MaxValue })
        {
            foreach (var (carrier, mode) in new (byte[], PdfWriteOptions?)[] { (pages, options), (Carrier("", "", ""), null) })
            {
                var error = Refuse<ArgumentOutOfRangeException>(carrier, [Request("first.csv", 1), Request("second.csv", 3, number)], mode);
                Check(error.ParamName == "requests" && Equals(error.ActualValue, number) &&
                      error.Message.Contains("\"second.csv\"", StringComparison.Ordinal), "Expected the file and page number.");
            }
        }
        Refuse<ArgumentNullException>(pages, [Request("a.csv") with { PageNumbers = null! }], options);
        Refuse<ArgumentException>(Carrier("", "", ""), [Request("a.csv", 1) with { Relationship = null }]);
        Refuse<PdfException>(Write(pages, [Request("a.csv", 1)], options), [Request("b.csv", 1), Request("a.csv", 2)], Registration,
            PdfErrorCode.DuplicateAttachment);
    }

    private static void CheckCarriers(string fixtures)
    {
        // An ordinary PDF 1.7 has no associated files, so refuse the link instead of dropping it.
        byte[] ordinary = File.ReadAllBytes(Path.Combine(fixtures, "no-attachment.pdf"));
        Refuse<PdfException>(ordinary, [Request("a.csv", 1)], null, PdfErrorCode.UnsupportedFeature);

        byte[] signed = Carrier("", "", "", "2.0", "/Perms << /DocMDP 7 0 R >>");
        Refuse<PdfException>(signed, [Request("a.csv", 1)], null, PdfErrorCode.ProtectedDocument);
        Refuse<PdfException>(signed, [Request("a.csv", 9)], null, PdfErrorCode.ProtectedDocument);
        // Encrypted input opens for reading only, and that refusal comes first.
        using var readOnly = PdfDocument.OpenReadOnlyWithEmptyPassword(ordinary);
        using var output = new MemoryStream();
        var request = Request("a.csv", 1);
        Check(Expect<PdfException>(() => readOnly.WriteWithAttachment(request, output)).Code == PdfErrorCode.ProtectedDocument &&
              output.Length == 0 && request.Content.Position == 0, "Expected a read-only document to refuse the link.");
    }

    private static byte[] Carrier(string first, string second, string third, string version = "2.0", string catalog = "") => TestPdfFile.Build([
        $"<< /Type /Catalog /Pages 2 0 R {catalog} >>",
        "<< /Type /Pages /Count 3 /Kids [3 0 R 4 0 R 5 0 R] >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> {first} >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> {second} >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> {third} >>",
        "<< /Type /Filespec /F (outside.csv) >>",
        "<< /Type /Filespec /F (old.csv) /EF << /F 8 0 R >> >>",
        TestPdfFile.Stream("content of old.csv"), "[7 0 R]", "null"
    ], "/ID [<abcd><abcd>]", version);

    private static byte[] Pages(string fixtures)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.RegisterFont(File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf")));
        for (int i = 1; i <= 3; i++) builder.AddPage(300, 200).DrawText(font, 12, $"Page {i}", 36, 150);
        return builder.Finish();
    }

    private static PdfWriteOptions Conversion(byte[] profile) =>
        new() { Conversion = new PdfA3ConversionOptions(profile) { Metadata = new PdfA3Metadata { Title = "Page links" } } };

    private static PdfAttachmentRequest Request(string name, params int[] pages)
    {
        var content = new MemoryStream(Encoding.UTF8.GetBytes("content of " + name));
        bool data = name.EndsWith(".csv", StringComparison.Ordinal);
        return new PdfAttachmentRequest(name, data ? "text/csv" : "text/plain", content, content.Length)
        {
            Relationship = data ? "Data" : "Supplement", ModificationTime = DateTimeOffset.UnixEpoch, PageNumbers = pages
        };
    }

    private static byte[] Write(byte[] carrier, PdfAttachmentRequest[] requests, PdfWriteOptions? options = null)
    {
        using var pdf = PdfDocument.Open(carrier);
        using var output = new MemoryStream();
        pdf.WriteWithAttachments(requests, output, options);
        return output.ToArray();
    }

    private static T Refuse<T>(byte[] carrier, PdfAttachmentRequest[] requests, PdfWriteOptions? options = null,
        PdfErrorCode? code = null, PdfOpenOptions? openOptions = null) where T : Exception
    {
        using var pdf = PdfDocument.Open(carrier, options: openOptions);
        using var output = new MemoryStream();
        var error = Expect<T>(() => pdf.WriteWithAttachments(requests, output, options));
        Check((error as PdfException)?.Code == code, $"Expected {code}, got {error.Message}");
        Check(output.Length == 0 && requests.All(request => request.Content.Position == 0), "A refusal must come before reading or writing.");
        return error;
    }

    private static void CheckRevision(byte[] before, byte[] after) =>
        Check(after.AsSpan().StartsWith(before) && Revisions(after) == Revisions(before) + 1, "Expected one revision after the exact input.");

    private static int Revisions(byte[] pdf) => Encoding.Latin1.GetString(pdf).Split("startxref").Length;

    private static void CheckPages(byte[] bytes, params string[] expected)
    {
        using var pdf = PdfDocument.Open(bytes);
        var pages = pdf.ListPageAttachments();
        var names = pages.Select(page => string.Join(" ", page.Attachments.Select(file => file.DisplayName)));
        Check(names.SequenceEqual(expected), $"Unexpected page files: {string.Join(" | ", names)}");
        foreach (var file in pages.SelectMany(page => page.Attachments).Where(file => file.DisplayName is "new.csv" or "late.csv"))
            Check(file.Sources == (Document | PdfAttachmentSources.PageAf) && Text(pdf, file) == "content of " + file.DisplayName,
                "A linked file must keep its document registration and content.");
    }

    private static void CheckDocument(byte[] bytes, params string[] expected)
    {
        using var pdf = PdfDocument.Open(bytes);
        var files = pdf.ListAttachments();
        Check(files.Select(file => file.DisplayName).Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)),
            "Expected every file in the document's own listing.");
        Check(files.Where(file => file.NameTreeKeys.Count > 0).All(file => file.Sources == Document), "Expected both registrations.");
    }

    private static string Text(PdfDocument pdf, PdfAttachment file) => Encoding.UTF8.GetString(pdf.ReadAttachment(file.Handle).Span);

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private static T Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
