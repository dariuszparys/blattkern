using Raitung.Cii;
using Raitung.CodeLists;
using Raitung.Pdf.Tests.Carriers;
using Raitung.Tests;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace Raitung.Pdf.Tests;

public sealed class WriterProfileTests
{
    [Fact]
    public void Certification_marker_is_rejected_by_preflight_and_refused_by_the_writer()
    {
        var carrier = CarrierPatch.Apply(CarrierFactory.Simple(), patch =>
        {
            var signature = patch.Builder.AddObject(DictionaryToken.Empty.With(NameToken.Type, NameToken.Create("Sig")));
            var permissions = DictionaryToken.Empty.With("DocMDP", signature);
            patch.ChangeCatalog(catalog => catalog.With("Perms", permissions));
        });
        var problem = Assert.Single(HybridPdf.Check(carrier));
        Assert.Equal(PdfProblemKind.DigitallySigned, problem.Kind);
        Assert.EndsWith("Catalog permissions indicate a protected document.", problem.Message, StringComparison.Ordinal);

        using var output = new MemoryStream();
        using var source = new MemoryStream(carrier);
        var xmlBytes = CiiWriter.ToBytes(TestInvoices.Simple());
        using var xml = new MemoryStream(xmlBytes);
        var rejected = Assert.Throws<HybridPdfException>(() => HybridPdf.Create(source, xml, output));
        Assert.Equal(PdfProblemKind.DigitallySigned, Assert.Single(rejected.Problems).Kind);
        Assert.Null(rejected.InnerException);
        Assert.Equal(0, output.Length);

        // Without the pre-flight check the writer still refuses the protected carrier.
        var refused = Assert.Throws<HybridPdfException>(() => HybridPdf.CreateCore(carrier, xmlBytes, null, checkCarrier: false));
        var pdf = Assert.IsType<Blattkern.PdfException>(refused.InnerException);
        Assert.Equal(Blattkern.PdfErrorCode.ProtectedDocument, pdf.Code);
    }

    [Fact]
    public void Every_known_profile_round_trips_its_XML_and_container_metadata()
    {
        var carrier = CarrierFactory.Simple();
        var options = new HybridPdfOptions { Timestamp = ConformanceExportTests.Timestamp };
        foreach (var profile in InvoiceProfiles.All)
        {
            var xml = CiiWriter.ToBytes(TestInvoices.Simple() with { SpecificationIdentifier = profile.SpecificationIdentifier });
            var output = HybridPdf.Create(carrier, xml, options);
            var invoice = HybridPdf.Extract(output);
            Assert.NotNull(invoice);
            Assert.True(invoice.IsAssociatedFile);
            Assert.Equal(profile.FacturXFileName, invoice.FileName);
            Assert.Equal(profile.FacturXRelationship, invoice.Relationship?.ToString());
            Assert.Equal(xml, invoice.Xml.ToArray());
            using var independent = PdfDocument.Open(output);
            Assert.True(independent.TryGetXmpMetadata(out var metadata));
            var properties = metadata.GetXDocument().Descendants()
                .Where(e => e.Name.NamespaceName == "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#")
                .ToDictionary(e => e.Name.LocalName, e => e.Value, StringComparer.Ordinal);
            Assert.Equal(profile.FacturXFileName, properties["DocumentFileName"]);
            Assert.Equal(profile.FacturXDocumentType, properties["DocumentType"]);
            Assert.Equal(profile.FacturXConformanceLevel, properties["ConformanceLevel"]);
            Assert.Equal(profile.FacturXVersion, properties["Version"]);
        }
    }
}
