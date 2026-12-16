using System.Globalization;
using System.Text;
using Blattkern;

// The carrier inspection reports exactly the signed carriers the writer refuses, with the writer's reason.
internal static class SignatureChecks
{
    private const string Prefix =
        "The PDF is signed, certified or timestamped, or its signature status cannot be established, so an update would alter a protected document: ";

    internal static void Run(string fixtures)
    {
        const string page = "<< /Type /Pages /Count 1 /Kids [3 0 R] >>";
        const string leaf = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>";
        const string annotated = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Annots [4 0 R] >>";
        const string catalog = "<< /Type /Catalog /Pages 2 0 R >>";
        const string form = "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>";
        const string flagged = "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /SigFlags 1 >> >>";
        const string emptyWidget = "<< /Type /Annot /Subtype /Widget /FT /Sig /T (unsigned) /Rect [0 0 0 0] >>";

        Signed(Pdf([
            "<< /Type /Catalog /Pages 2 0 R /Perms << /DocMDP 4 0 R >> >>", page, leaf,
            "<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>"]),
            "Catalog permissions indicate a protected document.");
        Signed(Pdf([form, page, leaf, "<< /FT /Sig /T (approval) /V 5 0 R >>",
            "<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>"]),
            "A form field contains a signature or document timestamp.");
        Signed(Pdf([form, page, leaf, "<< /FT /Sig /Kids [5 0 R] >>",
            "<< /Parent 4 0 R /V << /Type /DocTimeStamp /SubFilter /ETSI.RFC3161 /Contents <ab> >> >>"]),
            "A form field contains a signature or document timestamp.");
        // A signature in an earlier revision still counts after a later revision removes the value.
        Signed(Revise(Pdf([form.Replace("/Catalog", "6 0 R"), page, leaf, "<< /FT /Sig /V 5 0 R >>",
            "<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>", "/Catalog"]), 1, catalog),
            "A form field contains a signature or document timestamp.");
        // A later type correction must not mask a catalog whose signature status was unknown.
        Signed(Revise(Pdf([catalog.Replace("/Catalog", "4 0 R"), page, leaf, "/Wrong"]), 4, "/Catalog"),
            "Cannot establish signature status of the catalog.");
        Signed(Revise(Pdf([form, page, leaf, "<< /FT /Sig /T (approval) /V 5 0 R >>",
            "<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>"]), 4, "<< /FT /Sig /T (approval) >>"),
            "A form field contains a signature or document timestamp.");
        Signed(Pdf(["<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields 9 0 R >> >>", page, leaf]),
            "Cannot establish signature status from the form or permissions in a revision.");
        Signed(Pdf(["<< /Type /Catalog >>"]), "Cannot establish signature status from the page tree.");
        Signed(Pdf([catalog, page, "<< /Type /Page /Parent 2 0 R /Kids [4 0 R] >>", leaf]),
            "Cannot establish signature status from the page tree.");
        byte[] orphan = Pdf([catalog, page, annotated,
            "<< /Type /Annot /Subtype /Widget /FT /Sig /V 5 0 R >>",
            "<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>"]);
        Signed(orphan, "A page widget is outside the interactive form field hierarchy.");
        Signed(Revise(orphan, 3, leaf), "A page widget is outside the interactive form field hierarchy.");
        Signed(Pdf([catalog, page, annotated,
            "<< /Type /Annot /Subtype /Widget /Parent 5 0 R >>", "<< /FT /Sig /V 6 0 R >>",
            "<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>"]),
            "A page widget is outside the interactive form field hierarchy.");
        Signed(Pdf([catalog, page, annotated, "<< /Type /Annot /V << /Type /DocTimeStamp >> >>"]),
            "A page annotation contains a signature or document timestamp.");
        Signed(Pdf([flagged, page, annotated,
            "<< /Type /Annot /Subtype /Widget /FT /Sig /V 5 0 R >>",
            "<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>"]),
            "A form field contains a signature or document timestamp.");
        Signed(Pdf([flagged, page, leaf, "<< /FT /Tx >>"]),
            "The interactive form declares a signature field but none was found.");
        foreach (string flags in new[] { "2", "3", "4", "/Invalid" })
            Signed(Pdf([$"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /SigFlags {flags} >> >>", page, leaf]),
                "Interactive form signature flags indicate a protected document.");

        Unsigned(Pdf([form, page, leaf, "<< /FT /Sig /T (unsigned) >>"]), "An empty signature field");
        Unsigned(Pdf([form, page, annotated, emptyWidget]), "A declared empty signature widget");
        Unsigned(Pdf([flagged, page, annotated, emptyWidget]), "An empty signature widget with SigFlags 1");
        Unsigned(Pdf(["<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] /SigFlags 1 >> >>", page, annotated,
            "<< /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [0 0 0 0] >>", "<< /FT /Sig /Kids [4 0 R] >>"]),
            "An empty signature widget with an inherited field type");
        Unsigned(Pdf(["<< /Type /Catalog /Pages 2 0 R /Perms << /DocMDP null >> >>", page, leaf]),
            "Null catalog permissions");
        Unsigned(File.ReadAllBytes(Path.Combine(fixtures, "reader", "forward-prev.pdf")), "A linearized carrier");
    }

    private static byte[] Pdf(string[] objects) => TestPdfFile.Build(objects, version: "1.7");

    private static void Signed(byte[] pdf, string reason)
    {
        using var document = PdfDocument.Open(pdf);
        var findings = document.InspectPdfA3Carrier().Findings.Where(finding => finding.Kind == PdfA3FindingKind.DigitallySigned).ToList();
        if (findings is not [{ } finding] || finding.Message != Prefix + reason)
            throw new InvalidDataException($"Expected one signed finding for '{reason}': {string.Join(", ", findings)}");
        try
        {
            document.RepairPdfA3Carrier(CarrierRepairChecks.All);
            throw new InvalidDataException("Accepted a signed carrier for repair.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.ProtectedDocument && error.Message == reason) { }
        using var content = new MemoryStream("x"u8.ToArray());
        using var output = new MemoryStream();
        try
        {
            document.WriteWithAttachment(new PdfAttachmentRequest("new.txt", "text/plain", content, 1), output);
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.ProtectedDocument && error.Message == reason)
        {
            if (content.Position != 0) throw new InvalidDataException("Refused write read the attachment.");
            if (output.Length != 0) throw new InvalidDataException("Refused write modified its destination.");
            return;
        }
        throw new InvalidDataException($"The writer accepted a carrier the inspection reported as signed: {reason}");
    }

    private static void Unsigned(byte[] pdf, string description)
    {
        using var document = PdfDocument.Open(pdf);
        if (document.InspectPdfA3Carrier().Findings.Any(finding => finding.Kind == PdfA3FindingKind.DigitallySigned))
            throw new InvalidDataException($"{description} was reported as signed.");
        document.RepairPdfA3Carrier(CarrierRepairChecks.All);
        using var content = new MemoryStream("x"u8.ToArray());
        using var output = new MemoryStream();
        document.WriteWithAttachment(new PdfAttachmentRequest("new.txt", "text/plain", content, 1), output);
    }

    // Appends a classic revision that redefines one object of a TestPdfFile carrier.
    private static byte[] Revise(byte[] carrier, int number, string value)
    {
        string original = Encoding.Latin1.GetString(carrier);
        long prev = long.Parse(original[(original.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0],
            CultureInfo.InvariantCulture);
        string size = original[(original.LastIndexOf("/Size ", StringComparison.Ordinal) + 6)..].Split(' ')[0];
        var text = new StringBuilder(original);
        long offset = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{value}\nendobj\n");
        long xref = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n{number} 1\n{offset:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {size} /Root 1 0 R /Prev {prev} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }
}
