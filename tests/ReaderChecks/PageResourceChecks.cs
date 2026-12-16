using System.Text;
using Blattkern;

internal static class PageResourceChecks
{
    private const string Image = "<< /Type /XObject /Subtype /Image /ColorSpace /DeviceGray /Width 1 /Height 1 " +
        "/BitsPerComponent 8 /Length 1 >>\nstream\nx\nendstream";
    private static readonly PdfWriteOptions[] ArchivalModes =
    [
        new() { Conversion = new("icc"u8.ToArray()), ReplacementXmp = "<xmp/>"u8.ToArray() },
        new() { IsPdfA3 = true }
    ];

    internal static void Run()
    {
        CheckSharedResources();
        const string resources = "<< /XObject << /I0 10 0 R >> >>";
        const string page = "<< /Type /Page /Parent 3 0 R /Contents [8 0 R 9 0 R]";
        foreach (string source in new[] { resources, "11 0 R" })
        {
            byte[] carrier = TestPdfFile.Build([
                "<< /Type /Catalog /Pages 2 0 R >>",
                $"<< /Type /Pages /MediaBox [0 0 100 100] /Count 4 /Kids [3 0 R] /Resources {source} >>",
                "<< /Type /Pages /Parent 2 0 R /Count 4 /Kids [4 0 R 5 0 R 6 0 R 7 0 R] /Resources 12 0 R >>",
                $"{page} >>", $"{page} /Resources null >>", $"{page} /Resources 12 0 R >>",
                $"{page} /Resources 11 0 R >>",
                TestPdfFile.Stream("q /I0"), TestPdfFile.Stream("Do Q"), Image, resources, "null"
            ], "/ID [<abcd><abcd>]", "1.7");

            using var pdf = PdfDocument.Open(carrier);
            if (pdf.InspectPdfA3Carrier().Findings.Count != 0 || !HasFourImagePages(pdf))
                throw new InvalidDataException("Failed to resolve inherited page images.");
            foreach (var options in ArchivalModes.Prepend(PdfWriteOptions.Default))
            {
                byte[] result = Append(pdf, options);
                bool archival = options.IsPdfA3 || options.Conversion != null;
                string revision = Encoding.Latin1.GetString(result.AsSpan(carrier.Length));
                if (!result.AsSpan().StartsWith(carrier) || revision.Contains("\n7 0 obj\n") ||
                    revision.Contains("\n3 0 obj\n") || revision.Contains("\n2 0 obj\n"))
                    throw new InvalidDataException("Changed the original carrier, page tree or local page.");
                foreach (int number in new[] { 4, 5, 6 })
                    if (revision.Contains($"\n{number} 0 obj\n") != archival)
                        throw new InvalidDataException("Expected page-local resources only on archival updates.");
                if (archival)
                {
                    string reference = source == resources ? "13 0 R" : source;
                    if (revision.Split($"/Resources {reference}").Length != 4)
                        throw new InvalidDataException("The three pages must share a single resource dictionary.");
                }
                using var reopened = PdfDocument.Open(result);
                if (!HasFourImagePages(reopened) ||
                    !reopened.ReadAttachment(reopened.ListAttachments().Single().Handle).Span.SequenceEqual("<invoice/>"u8))
                    throw new InvalidDataException("An attachment update lost inherited images or invoice bytes.");
            }
        }
    }

    private static bool HasFourImagePages(PdfDocument pdf)
    {
        var pages = pdf.ReadPageEvidence();
        return pages.Count == 4 && pages.All(p => p is { ImageCount: 1, Error: null });
    }

    private static void CheckSharedResources()
    {
        // The intermediate node overrides the root. A large dictionary shared by
        // several pages must fit the budget before and after the first update.
        string padding = string.Concat(Enumerable.Repeat("0 ", 350));
        byte[] carrier = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /MediaBox [0 0 100 100] /Count 4 /Kids [3 0 R] /Resources << >> >>",
            "<< /Type /Pages /Parent 2 0 R /Count 4 /Kids [4 0 R 5 0 R 6 0 R 7 0 R] /Resources 9 0 R >>",
            .. Enumerable.Repeat("<< /Type /Page /Parent 3 0 R /Contents 8 0 R >>", 4),
            TestPdfFile.Stream("/I0 Do"), $"<< /XObject << /I0 10 0 R >> /Private [{padding}] >>", Image
        ], "/ID [<abcd><abcd>]", "1.7");
        var limits = new PdfOpenOptions { MaximumParsedValues = 1200 };
        using var pdf = PdfDocument.Open(carrier, options: limits);
        if (!HasFourImagePages(pdf))
            throw new InvalidDataException("Failed to read the four pages with inherited resources.");
        foreach (var options in ArchivalModes)
        {
            byte[] result = Append(pdf, options);
            if (Encoding.Latin1.GetString(result.AsSpan(carrier.Length)).Split("/Resources 9 0 R").Length != 5)
                throw new InvalidDataException("A nearer resource dictionary did not override the root.");
            using var reopened = PdfDocument.Open(result, options: limits);
            if (reopened.InspectPdfA3Carrier().Findings.Count != 0)
                throw new InvalidDataException("Shared page resources failed inspection after an archival update.");
            if (!HasFourImagePages(reopened))
                throw new InvalidDataException("Lost shared page images after an archival update.");
        }
    }

    internal static byte[] Append(PdfDocument pdf, PdfWriteOptions options)
    {
        using var content = new MemoryStream("<invoice/>"u8.ToArray());
        using var output = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest("invoice.xml", "text/xml", content, content.Length)
        {
            Relationship = options.IsPdfA3 || options.Conversion != null ? "Data" : null,
            ModificationTime = DateTimeOffset.UnixEpoch
        }, output, options);
        return output.ToArray();
    }
}
