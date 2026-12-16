using Blattkern;

internal static class IndirectNameChecks
{
    internal static void Run()
    {
        Check(Carrier());
        Check(Carrier(catalog: "7 0 R"));
        Check(Carrier(metadata: "8 0 R"));
        Check(Carrier(subtype: "9 0 R"));
        Check(Carrier("7 0 R", "8 0 R", "9 0 R"));

        // Object 10 refers to itself. Object 6 is a stream, and object 11 is absent.
        foreach (string invalid in new[] { "/Wrong", "null", "10 0 R", "7 1 R", "6 0 R", "11 0 R" })
        {
            using var pdf = PdfDocument.Open(Carrier(catalog: invalid, extra: "10 0 R"));
            Reject(() => pdf.ListAttachments());
            Reject(() => pdf.ListFileSpecifications());
            using var badType = PdfDocument.Open(Carrier(metadata: invalid, extra: "10 0 R"));
            using var badSubtype = PdfDocument.Open(Carrier(subtype: invalid, extra: "10 0 R"));
            using var output = new MemoryStream();
            Reject(() => badType.TryCopyCatalogXmpTo(output));
            Reject(() => badSubtype.TryCopyCatalogXmpTo(output));
            if (output.Length != 0) throw new InvalidDataException("Returned metadata with an invalid type.");
        }
    }

    private static byte[] Carrier(string catalog = "/Catalog", string metadata = "/Metadata", string subtype = "/XML",
        string extra = "null") =>
        TestPdfFile.Build([
            $"<< /Type {catalog} /Pages 2 0 R /Metadata 6 0 R /Names << /EmbeddedFiles << /Names [(factur-x.xml) 4 0 R] >> >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources << >> >>",
            "<< /Type /Filespec /F (factur-x.xml) /EF << /F 5 0 R >> >>",
            "<< /Type /EmbeddedFile /Subtype /text#2Fxml /Length 4 >>\nstream\n<d/>\nendstream",
            $"<< /Type {metadata} /Subtype {subtype} /Length 6 >>\nstream\n<xmp/>\nendstream",
            "/Catalog", "/Metadata", "/XML", extra
        ], version: "1.7");

    private static void Check(byte[] carrier)
    {
        using var pdf = PdfDocument.Open(carrier);
        Verify(pdf);
        using var content = new MemoryStream("test"u8.ToArray());
        using var output = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest("test.txt", "text/plain", content, 4), output);
        using var reopened = PdfDocument.Open(output.ToArray());
        Verify(reopened);
        var appended = reopened.ListAttachments().Single(a => a.DisplayName == "test.txt");
        if (!reopened.ReadAttachment(appended.Handle).Span.SequenceEqual("test"u8))
            throw new InvalidDataException("Could not round-trip the added file.");
    }

    private static void Verify(PdfDocument pdf)
    {
        var file = pdf.ListAttachments().Single(a => a.DisplayName == "factur-x.xml");
        var spec = pdf.ListFileSpecifications().Single(a => a.DisplayName == "factur-x.xml");
        using var xmp = new MemoryStream();
        if (file.MediaType != "text/xml" || !pdf.ReadAttachment(file.Handle).Span.SequenceEqual("<d/>"u8) ||
            pdf.ReadEmbeddedFile(spec.Handle) is not { } payload || !payload.Span.SequenceEqual("<d/>"u8) ||
            pdf.ReadPageEvidence() is not [{ Error: null, CropBox.Right: 300, CropBox.Top: 500 }] ||
            pdf.InspectPdfA3Carrier().Findings.Count != 0 ||
            !pdf.TryCopyCatalogXmpTo(xmp) || !xmp.ToArray().AsSpan().SequenceEqual("<xmp/>"u8))
            throw new InvalidDataException("Unexpected file, page, inspection or metadata result for a type name.");
    }

    private static void Reject(Action read)
    {
        try { read(); }
        catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf) { return; }
        throw new InvalidDataException("Accepted an invalid type name.");
    }
}
