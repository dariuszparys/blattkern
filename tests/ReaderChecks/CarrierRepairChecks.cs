using Blattkern;

internal static class CarrierRepairChecks
{
    internal static readonly PdfCarrierRepairOptions All = new()
    {
        Repairs = PdfCarrierRepairs.ImageInterpolation | PdfCarrierRepairs.AnnotationPrintFlag | PdfCarrierRepairs.Actions
    };

    internal static void Run()
    {
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << /Pic 5 0 R >> >> /Annots [6 0 R] /Contents 4 0 R >>";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R /OpenAction 7 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", page,
            TestPdfFile.Stream("q /Pic Do Q"),
            "<< /Type /XObject /Subtype /Image /ColorSpace /DeviceGray /Width 1 /Height 1 /BitsPerComponent 8 /Interpolate true /Length 1 >>\nstream\nx\nendstream",
            "<< /Type /Annot /Subtype /Link /Rect [0 0 0 0] /AA << /E << /S /Launch /F (example.txt) >> >> >>",
            "<< /S /JavaScript /JS () >>"
        ];
        byte[] source = TestPdfFile.Build(objects, version: "1.7");
        using var pdf = PdfDocument.Open(source);
        var unchanged = pdf.RepairPdfA3Carrier(new());
        if (!unchanged.Pdf.Span.SequenceEqual(source) || unchanged.AppliedRepairs.Count != 0 || unchanged.Inspection.Findings.Count == 0)
            throw new InvalidDataException("Carriers must be repaired only on request.");
        var result = pdf.RepairPdfA3Carrier(All);
        if (!result.Pdf.Span.StartsWith(source) || !result.Pdf.Span.SequenceEqual(pdf.RepairPdfA3Carrier(All).Pdf.Span) ||
            result.Inspection.Findings.Count != 0 ||
            !result.AppliedRepairs.Contains(new(PdfCarrierRepairs.ImageInterpolation, 5, 0, 1)) ||
            !result.AppliedRepairs.Contains(new(PdfCarrierRepairs.AnnotationPrintFlag, 6, 0, 1)) ||
            !result.AppliedRepairs.Contains(new(PdfCarrierRepairs.Actions, 1, 0, null)))
            throw new InvalidDataException("Incremental PDF/A repairs, locations or inspection differed.");
        using var repaired = PdfDocument.Open(result.Pdf);
        if (repaired.ReadPageEvidence() is not [{ ImageCount: 1, Error: null }] ||
            !repaired.RepairPdfA3Carrier(All).Pdf.Span.SequenceEqual(result.Pdf.Span))
            throw new InvalidDataException("Reopening or reapplying repairs changed the carrier.");

        // One supported use can be unlinked while a different use keeps the target alive.
        objects[0] = "<< /Type /Catalog /Pages 2 0 R /OpenAction 7 0 R /Other 7 0 R >>";
        using var shared = PdfDocument.Open(TestPdfFile.Build(objects));
        var partial = shared.RepairPdfA3Carrier(new() { Repairs = PdfCarrierRepairs.Actions });
        if (!partial.Inspection.Findings.Any(f => f.Kind == PdfA3FindingKind.ForbiddenAction) ||
            !partial.Inspection.Findings.Any(f => f.Kind == PdfA3FindingKind.ForbiddenAnnotation) ||
            partial.AppliedRepairs.Any(r => r.ObjectNumber == 7))
            throw new InvalidDataException("A shared action or an unselected finding was lost.");

        // The child's field type is inherited. Object 6 is an XObject resource map with the same keys as a field.
        using var fields = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject 6 0 R >> /Contents 4 0 R >>",
            TestPdfFile.Stream("/AA Do"),
            "<< /Type /XObject /Subtype /Image /ColorSpace /DeviceGray /Width 1 /Height 1 /BitsPerComponent 8 /Length 1 >>\nstream\nx\nendstream",
            "<< /FT 5 0 R /AA 5 0 R >>", "<< /FT /Tx /Kids [8 0 R] >>",
            "<< /Parent 7 0 R /T (field) /AA << /K << /S /Named /N /NextPage >> >> >>"
        ]));
        if (fields.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.ForbiddenAction }])
            throw new InvalidDataException("Only the AcroForm field has an additional action.");
        var fieldRepair = fields.RepairPdfA3Carrier(All);
        using var preserved = PdfDocument.Open(fieldRepair.Pdf);
        if (fieldRepair.AppliedRepairs is not [{ ObjectNumber: 8, Kind: PdfCarrierRepairs.Actions }] ||
            fieldRepair.Inspection.Findings.Count != 0 || preserved.ReadPageEvidence() is not [{ ImageCount: 1, Error: null }])
            throw new InvalidDataException("Removing a field action changed the page resources.");

        byte[] chainedSource = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /OpenAction 3 0 R >>",
            "<< /Type /Pages /Count 0 /Kids [] >>",
            "<< /S /Named /N /NextPage /Next [<< /S /JavaScript /P null /JS () >> 4 0 R] >>",
            "<< /S /Launch /P null /F (example.txt) >>"
        ]);
        using var chained = PdfDocument.Open(chainedSource);
        var chainedRepair = chained.RepairPdfA3Carrier(new() { Repairs = PdfCarrierRepairs.Actions });
        if (!chainedRepair.Pdf.Span.StartsWith(chainedSource) || chainedRepair.Inspection.Findings.Count != 0 ||
            !chainedRepair.AppliedRepairs.Contains(new(PdfCarrierRepairs.Actions, 1, 0, null)) ||
            !chainedRepair.AppliedRepairs.Contains(new(PdfCarrierRepairs.Actions, 3, 0, null)) ||
            !chainedRepair.AppliedRepairs.Contains(new(PdfCarrierRepairs.Actions, 4, 0, null)))
            throw new InvalidDataException("A chained catalog action survived repair.");

        byte[] allowedSource = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /Named /N /NextPage /Next << /S /Named /N /LastPage >> >> >>",
            "<< /Type /Pages /Count 0 /Kids [] >>"
        ]);
        using var allowed = PdfDocument.Open(allowedSource);
        var allowedRepair = allowed.RepairPdfA3Carrier(new() { Repairs = PdfCarrierRepairs.Actions });
        if (!allowedRepair.Pdf.Span.SequenceEqual(allowedSource) || allowedRepair.AppliedRepairs.Count != 0 ||
            allowedRepair.Inspection.Findings.Count != 0)
            throw new InvalidDataException("Allowed named action chains must remain unchanged.");
    }
}
