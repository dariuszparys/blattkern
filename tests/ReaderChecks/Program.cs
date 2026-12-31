using Blattkern;

if (args is ["--inspect-carriers", .. var paths])
{
    foreach (string inputPath in paths)
    {
        using var candidate = PdfDocument.Open(inputPath);
        try
        {
            var report = candidate.InspectPdfA3Carrier();
            Console.WriteLine(report.HasPdfA3Header ? string.Join(",", report.Findings.Select(f => f.Kind)) : "UnsupportedHeader");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.UnsupportedFeature &&
            (error.Message.Contains("6.1.9", StringComparison.Ordinal) || error.Message.Contains("6.1.7.1", StringComparison.Ordinal)))
        {
            Console.WriteLine(error.Code);
        }
    }
    return;
}
if (args is ["--convert-carriers", .. var inputs])
{
    foreach (string path in inputs)
    {
        using var candidate = PdfDocument.Open(path);
        using var packet = new MemoryStream();
        if (candidate.InspectPdfA3Carrier().Findings.Count != 0 || !candidate.TryCopyCatalogXmpTo(packet))
            throw new InvalidDataException($"Unexpected preflight result for {path}.");
        File.WriteAllBytes(Path.ChangeExtension(path, "converted.pdf"), PageResourceChecks.Append(candidate,
            new PdfWriteOptions { Conversion = new(), ReplacementXmp = packet.ToArray() }));
    }
    return;
}
if (args is ["--repair-carrier", var carrier, var destination, .. var fonts])
{
    using var carrierPdf = PdfDocument.Open(carrier);
    var options = CarrierRepairChecks.All;
    if (fonts is ["--correct-widths", .. var supplied])
    {
        fonts = supplied;
        options = options with { Repairs = options.Repairs | PdfCarrierRepairs.CorrectTrueTypeWidths };
    }
    if (fonts.Length > 0)
        options = options with
        {
            Repairs = options.Repairs | PdfCarrierRepairs.EmbedTrueTypeFonts,
            FontResolver = name => File.ReadAllBytes(fonts is [var path] ? path :
                fonts.Single(file => Path.GetFileNameWithoutExtension(file) == name))
        };
    var result = carrierPdf.RepairPdfA3Carrier(options);
    if (result.Inspection.Findings.Count != 0 || result.AppliedRepairs.Count == 0)
        throw new InvalidDataException($"Unexpected repair result for {carrier}: {string.Join(", ", result.Inspection.Findings)} {string.Join(", ", result.Fonts)}");
    File.WriteAllBytes(destination, result.Pdf.ToArray());
    return;
}
if (args.Length != 1)
    throw new ArgumentException("Supply the path to the fixtures directory.");
ParserInputChecks.Run(args[0]);
OffsetChecks.Run();
CrossReferenceChecks.Run(args[0]);
HeaderChecks.Run(args[0]);
IndirectNameChecks.Run();
DirectAttachmentChecks.Run(args[0]);
PageAttachmentChecks.Run(args[0]);
FigureAttachmentChecks.Run();
AttachmentDetailChecks.Run();
ParserLimitChecks.Run(args[0]);
HostileInputChecks.Run();
CarrierRepairChecks.Run();
CarrierFontChecks.Run(args[0]);
CarrierWidthChecks.Run(args[0]);
OwnedAttachmentChecks.Run(args[0]);
PageEvidenceChecks.Run(args[0]);
InlineImageChecks.Run();
PageResourceChecks.Run();
AttachmentFilterChecks.Run();
PreflightChecks.Run();
SignatureChecks.Run(args[0]);
EmptyPasswordChecks.Run();
EncryptionChecks.Run(args[0]);
SignatureReadingChecks.Run(args[0]);
SignatureTrustChecks.Run(args[0]);
TrustedListChecks.Run(args[0]);
string source = Path.Combine(args[0], "reader", "tree-associated.pdf");
byte[] expected = File.ReadAllBytes(Path.Combine(args[0], "factur-x.xml"));
using var pdf = PdfDocument.Open(File.ReadAllBytes(source));
var attachments = pdf.ListAttachments();
Check(attachments.Count == 4, "Expected four distinct embedded Filespecs.");
var invoice = attachments[0];
Check(invoice.DisplayName == "factur-x.xml" && invoice.FileName == "invoice-fallback.xml" &&
      invoice.UnicodeFileName == invoice.DisplayName, "Filespec filename precedence");
Check(invoice.Relationship == "Alternative" && invoice.MediaType == "text/xml" &&
      invoice.DeclaredSize == expected.LongLength, "Invoice metadata and declared size");
Check(invoice.Sources == (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf), "Merged discovery flags");
Check(invoice.NameTreeKeys is [{ Text: "a-key", Position: 0 }, { Text: "f-key", Position: 1 }] &&
      invoice.NameTreeKeys[0].Bytes.Span.SequenceEqual("a-key"u8), "Tree aliases and traversal positions");
Check(Read(pdf, invoice).AsSpan().SequenceEqual(expected), "Invoice payload");
Check(attachments[1].DisplayName == "duplicate.xml" && attachments[2].DisplayName == "duplicate.xml", "Duplicate names");
Check(attachments[1].NameTreeKeys is [{ Text: "z-key", Position: 2 }] &&
      attachments[1].Sources == PdfAttachmentSources.EmbeddedFiles &&
      Read(pdf, attachments[1]).AsSpan().SequenceEqual("tree duplicate\n"u8), "Name-tree duplicate");
Check(attachments[2].NameTreeKeys.Count == 0 && attachments[2].Sources == PdfAttachmentSources.CatalogAf &&
      Read(pdf, attachments[2]).AsSpan().SequenceEqual("associated duplicate\n"u8), "Associated duplicate");
var associated = attachments[3];
Check(associated.DisplayName == "annexe-é(1).xml" && associated.UnicodeFileName == associated.DisplayName &&
      associated.FileName == "annexe-e(1).xml" && associated.Sources == PdfAttachmentSources.CatalogAf,
    "AF-only filename, Unicode precedence and escaped ASCII fallback");

using var input = File.OpenRead(Path.Combine(args[0], "reader", "object-stream.pdf"));
using (var compressed = PdfDocument.Open(input, leaveOpen: true))
{
    var file = compressed.ListAttachments().Single();
    Check(Read(compressed, file).AsSpan().SequenceEqual(expected), "Compressed Filespec on seekable input");
    try { compressed.CopyAttachmentTo(invoice.Handle, Stream.Null); throw new Exception("Accepted a foreign handle."); }
    catch (ArgumentException) { }
    try { compressed.ListAttachments(new CancellationToken(true)); throw new Exception("Ignored cancellation."); }
    catch (OperationCanceledException) { }
}
Check(input.CanRead, "Stream ownership");
using var unsupported = PdfDocument.Open(Path.Combine(args[0], "reader", "unsupported-payload.pdf"));
Check(unsupported.ListAttachments().Count == 1, "Listing must not decode attachment payloads.");
Console.WriteLine("Verified discovery order, aliases, metadata, handles and payloads through the library API.");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

static byte[] Read(PdfDocument document, PdfAttachment file)
{
    using var output = new MemoryStream();
    document.CopyAttachmentTo(file.Handle, output);
    return output.ToArray();
}
