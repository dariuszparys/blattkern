using Blattkern;

internal static class HeaderChecks
{
    internal static void Run(string fixtures)
    {
        using var magick = PdfDocument.Open(Path.Combine(fixtures, "corpus", "files", "imagemagick-lzw.pdf"));
        CheckImage(magick);
        if (magick.InspectPdfA3Carrier().HasPdfA3Header)
            throw new InvalidDataException("ImageMagick's header has no binary comment.");

        foreach (string version in new[] { "1.1", "1.2" })
        {
            using var tiff = PdfDocument.Open(Carrier(version, " \n"));
            CheckImage(tiff);
            CheckAppend(tiff, PdfWriteOptions.Default, allowed: false);
        }

        // The CRLF, space-LF and tab-LF carriers differ only at byte 8. All have a valid binary comment.
        foreach (string ending in new[] { "\n", "\r", "\r\n", " \n", "\t\n", " \r", "\t \r", " \t \t \r\n", new string(' ', 8183) + "\r\n" })
        {
            using var pdf = PdfDocument.Open(new MemoryStream(Carrier("1.7", ending)));
            CheckImage(pdf);
            bool archival = ending is "\n" or "\r" or "\r\n";
            var report = pdf.InspectPdfA3Carrier();
            if (report.Header != "%PDF-1.7" || report.HasPdfA3Header != archival || report.Findings.Count != 0)
                throw new InvalidDataException("Incorrect PDF/A-3 file header classification.");
            CheckAppend(pdf, PdfWriteOptions.Default, allowed: true);
            CheckArchivalUpdates(pdf, archival);
        }

        foreach (string ending in new[] { "\n\n", " \n\n", "\r\n\r\n" })
        {
            using var blank = PdfDocument.Open(Carrier("1.7", ending));
            if (blank.InspectPdfA3Carrier().HasPdfA3Header)
                throw new InvalidDataException("Accepted a binary comment on the third line.");
            CheckAppend(blank, PdfWriteOptions.Default, allowed: false);
            CheckArchivalUpdates(blank, allowed: false);
        }

        using var modern = PdfDocument.Open(Carrier("2.0", "\n"));
        if (modern.InspectPdfA3Carrier().HasPdfA3Header)
            throw new InvalidDataException("Accepted a PDF 2.0 header for PDF/A-3.");
        CheckAppend(modern, PdfWriteOptions.Default, allowed: true);
        CheckArchivalUpdates(modern, allowed: false);

        foreach (byte[] input in new[] { Carrier("1.7", ""), Carrier("1.7", " text\n"), Carrier("1.7", "\0\n"), Carrier("1.7", "\f\n"),
            Carrier("1.70", " \n"), Carrier("1x7", "\n"), new byte[] { 32 }.Concat(Carrier("1.7", "\n")).ToArray() })
        {
            try { PdfDocument.Open(input).Dispose(); }
            catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf) { continue; }
            throw new InvalidDataException("Accepted an invalid PDF header.");
        }
    }

    private static byte[] Carrier(string version, string ending) => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources << >> /Contents 4 0 R >>",
        TestPdfFile.Stream("BI /W 1 /H 1 /BPC 8 /CS /G ID x EI")
    ], "/ID [<abcd><abcd>]", version, headerEnd: ending);

    private static void CheckImage(PdfDocument pdf)
    {
        if (pdf.ReadPageEvidence() is not [{ Error: null, ImageCount: 1 }])
            throw new InvalidDataException("Expected one image on a single page.");
    }

    internal static void CheckArchivalUpdates(PdfDocument pdf, bool allowed, bool? conversionAllowed = null)
    {
        CheckAppend(pdf, new PdfWriteOptions { IsPdfA3 = true }, allowed);
        CheckAppend(pdf, new PdfWriteOptions
        {
            Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()), ReplacementXmp = "<xmp/>"u8.ToArray()
        }, conversionAllowed ?? allowed);
    }

    private static void CheckAppend(PdfDocument pdf, PdfWriteOptions options, bool allowed)
    {
        using var content = new MemoryStream(new byte[] { 0xff });
        using var output = new MemoryStream();
        bool archival = options.IsPdfA3 || options.Conversion != null;
        var request = new PdfAttachmentRequest("file.bin", "application/octet-stream", content, 1)
        {
            Relationship = archival ? "Data" : null, ModificationTime = DateTimeOffset.UnixEpoch
        };
        try { pdf.WriteWithAttachment(request, output, options); }
        catch (PdfException error) when (!allowed && error.Code == PdfErrorCode.UnsupportedFeature)
        {
            if (output.Length != 0 || (archival && content.Position != 0))
                throw new InvalidDataException("A refused update wrote output or consumed the archival attachment.");
            return;
        }
        if (!allowed) throw new InvalidDataException("Accepted a binary update on an ineligible carrier.");
        using var reopened = PdfDocument.Open(output.ToArray());
        if (reopened.ReadPageEvidence() is not [{ Error: null } page] || page.ImageCount != pdf.ReadPageEvidence().Single().ImageCount)
            throw new InvalidDataException("Lost page images in a binary update.");
        var files = reopened.ListAttachments();
        if (reopened.ReadAttachment(files.Single(a => a.FileName == "file.bin").Handle).Span is not [0xff])
            throw new InvalidDataException("Unexpected payload after a binary update.");
        foreach (var old in pdf.ListAttachments())
            if (!pdf.ReadAttachment(old.Handle).Span.SequenceEqual(reopened.ReadAttachment(files.Single(a => a.FileName == old.FileName).Handle).Span))
                throw new InvalidDataException("The update changed an existing attachment.");
    }
}
