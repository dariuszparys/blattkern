using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Blattkern;

internal static class PackageBackendChecks
{
    internal static bool TryRun(string[] args)
    {
        switch (args)
        {
            case ["backend-check", var root]:
                Run(root);
                return true;
            case ["write-fixtures", var fixtures, var output, var cultureName]:
                var culture = CultureInfo.GetCultureInfo(cultureName);
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;
                File.WriteAllBytes(Path.Combine(output, "searchable.pdf"), TextDrawingFixture.Create(fixtures));
                FlowReport.Create(fixtures, output);
                FlowReport.Append(fixtures, output);
                FlowReport.CreateComplete(fixtures, output);
                PumpReport.Create(fixtures, output);
                using (var report = PdfDocument.Open(Path.Combine(output, "report.pdf")))
                using (var packet = File.Create(Path.Combine(output, "report.xmp")))
                {
                    if (!report.TryCopyCatalogXmpTo(packet)) throw new InvalidDataException("Missing report XMP.");
                }
                Console.WriteLine(CultureInfo.CurrentCulture.Name);
                Console.WriteLine(CultureInfo.CurrentUICulture.Name);
                Console.WriteLine(RuntimeFeature.IsDynamicCodeSupported ? "jit" : "native-aot");
                Console.WriteLine(RuntimeInformation.FrameworkDescription);
                return true;
            default:
                return false;
        }
    }

    private static void Run(string root)
    {
        string fixtures = Path.Combine(root, "fixtures");
        CarrierRepairChecks.Run();
        CarrierFontChecks.Run(fixtures);
        ParserLimitChecks.Run(fixtures);
        OffsetChecks.Run();
        HeaderChecks.Run(fixtures);
        IndirectNameChecks.Run();
        CrossReferenceChecks.Run(fixtures);
        DirectAttachmentChecks.Run(fixtures);
        PageAttachmentChecks.Run(fixtures);
        PageEvidenceChecks.Run(fixtures);
        InlineImageChecks.Run();
        PageResourceChecks.Run();
        PreflightChecks.Run();
        SignatureChecks.Run(fixtures);
        SignatureReadingChecks.Run(fixtures);
        SignatureTrustChecks.Run(fixtures);
        TrustedListChecks.Run(fixtures);
        BatchAttachmentChecks.Run(fixtures);
        PageLinkChecks.Run(fixtures);
        byte[] carrier = File.ReadAllBytes(Path.Combine(root, "pilot", "fixtures", "carrier.pdf"));
        byte[] expected = File.ReadAllBytes(Path.Combine(root, "pilot", "fixtures", "factur-x.xml"));
        using var oracle = PdfDocument.Open(Path.Combine(root, "pilot", "reports", "invoice.pdf"));
        using var xmp = new MemoryStream();
        if (!oracle.TryCopyCatalogXmpTo(xmp)) throw new InvalidDataException("Missing pilot XMP.");

        using var document = PdfDocument.Open(carrier);
        var inspection = document.InspectPdfA3Carrier();
        if (!inspection.HasPdfA3Header || inspection.Findings.Count != 0) throw new InvalidDataException("Carrier preflight failed.");
        using var payload = new MemoryStream(expected);
        using var result = new MemoryStream();
        document.WriteWithAttachment(new PdfAttachmentRequest("factur-x.xml", "text/xml", payload, payload.Length)
        {
            Relationship = "Alternative", ModificationTime = DateTimeOffset.UnixEpoch
        }, result, new PdfWriteOptions { Conversion = new PdfA3ConversionOptions(default), ReplacementXmp = xmp.ToArray() });
        using var reopened = PdfDocument.Open(result.ToArray());
        var file = reopened.ListFileSpecifications().Single();
        if (file.DisplayName != "factur-x.xml" || file.Relationship != "Alternative" ||
            reopened.ReadEmbeddedFile(file.Handle) is not { } xml || !xml.Span.SequenceEqual(expected))
            throw new InvalidDataException("Packaged writer/extractor round trip failed.");
        var pages = reopened.ReadPageEvidence();
        if (pages.Count == 0 || pages.Any(p => p.Error.HasValue) || !pages.SelectMany(p => p.Glyphs).Any())
            throw new InvalidDataException("Packaged page evidence failed.");
    }
}
