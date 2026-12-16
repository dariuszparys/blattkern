using Blattkern;

internal static class ParserLimitChecks
{
    private const string ValueLimit = "total parsed value and operator limit";

    internal static void Run(string fixtures)
    {
        if (new PdfOpenOptions().MaximumParsedValues != 250_000)
            throw new InvalidDataException("Unexpected default parser limit.");
        foreach (int invalid in new[] { 0, -1 })
        {
            try
            {
                _ = new PdfOpenOptions { MaximumParsedValues = invalid };
                throw new InvalidDataException("Accepted a non-positive parser limit.");
            }
            catch (ArgumentOutOfRangeException error) when (error.ParamName == nameof(PdfOpenOptions.MaximumParsedValues)) { }
        }

        // Raitung #46: one numeric operand and one grayscale operator per repetition.
        byte[] carrier = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Contents 4 0 R >>",
            TestPdfFile.Stream(string.Concat(Enumerable.Repeat("0 g\n", 130_000)))
        ], version: "1.7");
        var raised = new PdfOpenOptions { MaximumParsedValues = 2_000_000 };
        using var ordinary = PdfDocument.Open(carrier);
        using var large = PdfDocument.Open(new MemoryStream(carrier), options: raised);
        Parallel.Invoke(
            () => ExpectLimit(() => ordinary.InspectPdfA3Carrier(), ValueLimit),
            () =>
            {
                var inspection = large.InspectPdfA3Carrier();
                if (!inspection.HasPdfA3Header || inspection.Findings.Count != 0)
                    throw new InvalidDataException("Unexpected preflight findings for the synthetic carrier.");
            });

        byte[] invoice = File.ReadAllBytes(Path.Combine(fixtures, "factur-x.xml"));
        byte[] updated = Append(large, invoice);
        if (!updated.AsSpan().StartsWith(carrier) || !updated.AsSpan().SequenceEqual(Append(large, invoice)))
            throw new InvalidDataException("Expected a reproducible incremental revision.");
        using var reopened = PdfDocument.Open(updated, options: raised);
        var attachment = reopened.ListAttachments().Single();
        if (attachment.DisplayName != "factur-x.xml" || !reopened.ReadAttachment(attachment.Handle).Span.SequenceEqual(invoice))
            throw new InvalidDataException("Attachment round trip failed for the large carrier.");

        using var small = PdfDocument.Open(carrier, options: new PdfOpenOptions { MaximumParsedValues = 8 });
        ExpectLimit(() => Append(small, invoice), ValueLimit);

        var singleValue = new PdfOpenOptions { MaximumParsedValues = 1 };
        ExpectLimit(() => PdfDocument.OpenReadOnlyWithEmptyPassword(carrier, options: singleValue).Dispose(), ValueLimit);
        using var deep = PdfDocument.Open(Path.Combine(fixtures, "reader", "tree-depth-65.pdf"), options: raised);
        ExpectLimit(() => deep.ListAttachments(), "exceeds 64 levels");

        // A traversal limit must remain distinguishable from a signature refusal.
        using var deepForm = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",
            "<< /FT /Sig /Kids [5 0 R] >>",
            .. Enumerable.Range(5, 63).Select(i => $"<< /Parent {i - 1} 0 R /Kids [{i + 1} 0 R] >>"),
            "<< /Parent 67 0 R >>"
        ], version: "1.7"));
        ExpectLimit(() => deepForm.InspectPdfA3Carrier(), "Form field depth");
        ExpectLimit(() => Append(deepForm, invoice), "Form field depth");

        // The catalog reaches the tail first. Reusing it must still count its depth from the link.
        using var shared = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /OpenAction 37 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>",
            "<< /Subtype /Link /F 4 /A 5 0 R >>",
            .. Enumerable.Range(5, 65).Select(number => $"<< /S /Named /N /NextPage /Next {number + 1} 0 R >>"),
            "<< /S /Named /N /LastPage >>"
        ]));
        ExpectLimit(() => shared.InspectPdfA3Carrier(), "nesting limit");
        ExpectLimit(() => shared.RepairPdfA3Carrier(new() { Repairs = PdfCarrierRepairs.Actions }), "nesting limit");

        CheckSharedPageDefaults();
    }

    private static void CheckSharedPageDefaults()
    {
        // The budget covers the tree and its shared defaults once. This includes
        // finding no CropBox after following the indirect nulls up to the root.
        string kids = string.Join(" ", Enumerable.Range(7, 16).Select(n => $"{n} 0 R"));
        const string defaults = "/Rotate 5 0 R /Resources 5 0 R /CropBox 5 0 R";
        byte[] bytes = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 16 /Kids [3 0 R] /MediaBox [0 0 300 500] /Rotate 90 /Resources 6 0 R >>",
            $"<< /Type /Pages /Parent 2 0 R /Count 16 /Kids [4 0 R] {defaults} >>",
            $"<< /Type /Pages /Parent 3 0 R /Count 16 /Kids [{kids}] {defaults} >>",
            "null", "<< >>",
            .. Enumerable.Repeat("<< /Type /Page /Parent 4 0 R >>", 16)
        ]);
        using var pdf = PdfDocument.Open(bytes, options: new PdfOpenOptions { MaximumParsedValues = 120 });
        var pages = pdf.ReadPageEvidence();
        if (pages.Count != 16 || pages.Any(p => p is not { Error: null, Rotation: 90, CropBox: { Right: 500, Top: 300 } }))
            throw new InvalidDataException("Lost shared defaults through indirect nulls.");

        using var limited = PdfDocument.Open(bytes, options: new PdfOpenOptions { MaximumParsedValues = 80 });
        ExpectLimit(() => limited.ReadPageEvidence(), ValueLimit);
    }

    private static byte[] Append(PdfDocument pdf, byte[] invoice)
    {
        using var content = new MemoryStream(invoice);
        using var output = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest("factur-x.xml", "text/xml", content, content.Length), output);
        return output.ToArray();
    }

    private static void ExpectLimit(Action operation, string message)
    {
        try { operation(); }
        catch (PdfException error) when (error.Code == PdfErrorCode.LimitExceeded &&
            error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new InvalidDataException($"Expected a LimitExceeded error containing '{message}'.");
    }
}
