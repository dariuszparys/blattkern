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
            CheckAppend(tiff, archival: false, allowed: false);
        }

        foreach (string ending in new[] { "\n", "\r", "\r\n", " \n", "\t \r", " \t \t \r\n", new string(' ', 8183) + "\r\n" })
        {
            using var pdf = PdfDocument.Open(new MemoryStream(Carrier("1.7", ending)));
            if (pdf.InspectPdfA3Carrier() is not { Header: "%PDF-1.7", HasPdfA3Header: true })
                throw new InvalidDataException("Did not find the binary comment on the second line.");
            CheckAppend(pdf, archival: false, allowed: true);
            CheckAppend(pdf, archival: true, allowed: true);
        }

        using var blank = PdfDocument.Open(Carrier("1.7", " \n\n"));
        if (blank.InspectPdfA3Carrier().HasPdfA3Header)
            throw new InvalidDataException("Accepted a binary comment on the third line.");
        CheckAppend(blank, archival: false, allowed: false);
        CheckAppend(blank, archival: true, allowed: false);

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

    private static void CheckAppend(PdfDocument pdf, bool archival, bool allowed)
    {
        using var content = new MemoryStream(new byte[] { 0xff });
        using var output = new MemoryStream();
        var request = new PdfAttachmentRequest("file.bin", "application/octet-stream", content, 1)
        {
            Relationship = archival ? "Data" : null, ModificationTime = DateTimeOffset.UnixEpoch
        };
        try { pdf.WriteWithAttachment(request, output, new PdfWriteOptions { IsPdfA3 = archival }); }
        catch (PdfException error) when (!allowed && error.Code == PdfErrorCode.UnsupportedFeature && output.Length == 0) { return; }
        if (!allowed) throw new InvalidDataException("Accepted a binary update on an ineligible carrier.");
        using var reopened = PdfDocument.Open(output.ToArray());
        CheckImage(reopened);
        if (reopened.ReadAttachment(reopened.ListAttachments().Single().Handle).Span is not [0xff])
            throw new InvalidDataException("Unexpected payload after a binary update.");
    }
}
