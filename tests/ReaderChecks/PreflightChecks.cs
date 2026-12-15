using Blattkern;

internal static class PreflightChecks
{
    internal static void Run()
    {
        CheckNullEntries();
        const string first = "BT (/Unused 14 Tf) Tj /F";
        const string second = "11 Tf (printed) Tj ET BI /W 4 /H 1 /BPC 8 /CS /G ID  EI  EI 0 0 0 0 k";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /NeedAppearances true /XFA [] >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] /Resources << /Font << /F 6 0 R /Unused 7 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents [4 0 R 5 0 R] >>",
            TestPdfFile.Stream(first), TestPdfFile.Stream(second),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>",
            "<< /FS << /Type /Filespec /F (other.txt) /EF << /F 9 0 R >> >> >>",
            "<< /Length 0 /F (external) >>\nstream\n\nendstream",
            "<< /A << /S /Launch >> >>"
        ];
        using var pdf = PdfDocument.Open(TestPdfFile.Build(objects));
        var report = pdf.InspectPdfA3Carrier();
        // The writer cannot establish the signature status of an XFA form, so the inspection reports it as signed.
        PdfA3Finding[] expected = [
            new(PdfA3FindingKind.DigitallySigned, "The PDF is signed, certified or timestamped, or its signature status cannot be established, " +
                "so an update would alter a protected document: Cannot establish signature status of the interactive form."),
            new(PdfA3FindingKind.UnsupportedAttachment, "The object 8 0 R holds an embedded file's specification as a direct dictionary."),
            new(PdfA3FindingKind.ForbiddenFormSetting, "The interactive form sets NeedAppearances to true."),
            new(PdfA3FindingKind.ForbiddenFormSetting, "The interactive form contains XFA."),
            new(PdfA3FindingKind.FontNotEmbedded, "Page 1 uses the font Helvetica, which is not embedded."),
            new(PdfA3FindingKind.DeviceColourNotCovered, "Page 1 uses DeviceCMYK, which the RGB output intent does not cover."),
            new(PdfA3FindingKind.ForbiddenFilter, "The stream 9 0 R refers to an external file."),
            new(PdfA3FindingKind.ForbiddenAction, "The object 10 0 R is a Launch action.")
        ];
        if (!report.HasPdfA3Header || report.Header != "%PDF-1.3" || !expected.SequenceEqual(report.Findings))
            throw new InvalidDataException($"Incorrect carrier inspection: {string.Join(", ", report.Findings)}");
        try
        {
            pdf.InspectPdfA3Carrier(new CancellationToken(true));
            throw new InvalidDataException("Preflight ignored cancellation.");
        }
        catch (OperationCanceledException) { }

        using var chained = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /OpenAction 3 0 R >>",
            "<< /Type /Pages /Count 0 /Kids [] >>",
            "<< /S /Named /N /NextPage /Next [<< /S /JavaScript /P null /JS () >> 4 0 R] >>",
            "<< /Type /Action /S /Launch /P null /F (example.txt) >>",
            "<< /Type /StructElem /S /JavaScript /P 6 0 R >>",
            "<< /Type /StructTreeRoot >>"
        ]));
        PdfA3Finding[] chainedActions =
        [
            new(PdfA3FindingKind.ForbiddenAction, "The object 3 0 R is a JavaScript action."),
            new(PdfA3FindingKind.ForbiddenAction, "The object 4 0 R is a Launch action.")
        ];
        if (!chainedActions.SequenceEqual(chained.InspectPdfA3Carrier().Findings))
            throw new InvalidDataException("Chained actions or a structure element were classified incorrectly.");

        const string link = "<< /Subtype /Link /F 4 /A << /S /Launch >> >>";
        using var direct = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 3 /Kids 5 0 R >>",
            $"<< /Type /Page /Parent 2 0 R /Annots [{link}] >>",
            $"[{link}]",
            $"[3 0 R 6 0 R << /Type /Page /Annots [{link}] >>]",
            "<< /Type /Page /Parent 2 0 R /Annots 4 0 R >>"
        ]));
        // The inline third page makes signature status uncertain. Its action still belongs to the /Kids array.
        var findings = direct.InspectPdfA3Carrier().Findings;
        if (findings is not [{ Kind: PdfA3FindingKind.DigitallySigned }, ..] ||
            !findings[0].Message.EndsWith("Cannot establish signature status from the page tree.", StringComparison.Ordinal))
            throw new InvalidDataException("A direct page must leave the signature status uncertain.");
        var owners = new[] { 3, 4, 5 }.Select(number =>
            new PdfA3Finding(PdfA3FindingKind.ForbiddenAction, $"The object {number} 0 R is a Launch action."));
        if (!owners.SequenceEqual(findings.Skip(1)))
            throw new InvalidDataException("A direct annotation action must be reported once at its enclosing object.");
    }

    private static void CheckNullEntries()
    {
        static IReadOnlyList<PdfA3Finding> Inspect(string catalog, string form)
        {
            using var pdf = PdfDocument.Open(TestPdfFile.Build([
                $"<< /Type /Catalog /Pages 2 0 R {catalog} /AcroForm << /Fields [] /NeedAppearances true {form} >> >>",
                "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /AA null >>", "null"
            ]));

            return pdf.InspectPdfA3Carrier().Findings;
        }

        var control = Inspect("", "");
        if (control is not [{ Kind: PdfA3FindingKind.ForbiddenFormSetting }, { Kind: PdfA3FindingKind.ForbiddenAction }] ||
            !Inspect("/AA null", "/XFA null").SequenceEqual(control))
            throw new InvalidDataException("Null catalog or form entries changed unrelated form or page findings.");
        foreach (var (aa, xfa) in new[] { ("4 0 R", "4 0 R"), ("<< >>", "[]") })
        {
            var actual = Inspect($"/AA {aa}", $"/XFA {xfa}");
            if (actual is not [{ Kind: PdfA3FindingKind.DigitallySigned }, { Kind: PdfA3FindingKind.ForbiddenAction },
                { Kind: PdfA3FindingKind.ForbiddenFormSetting }, { Kind: PdfA3FindingKind.ForbiddenFormSetting },
                { Kind: PdfA3FindingKind.ForbiddenAction }])
                throw new InvalidDataException("Lost findings for indirect or non-null catalog and form entries.");
        }
    }
}
