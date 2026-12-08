using System.Security.Cryptography;
using System.Text.Json;
using Raitung.CodeLists;
using Raitung.Pdf;
using Raitung.Validation;

// Source selections come from Raitung's existing conformance export, fetched public
// hybrid samples, and its committed CII test oracles. Keep the invoice bytes intact.
var references = typeof(HybridPdf).Assembly.GetReferencedAssemblies();
if (!references.Any(r => r.Name == "Blattkern") || references.Any(r => r.Name!.Contains("PdfPig")))
    throw new InvalidOperationException("The six-profile run requires the strict Blattkern consumer.");
var root = args[0];
var carrier = File.ReadAllBytes(args[1]);
var output = args[2];
var corpus = Path.Combine(root, ".tools/corpora/hybrid-samples");
var generated = Path.Combine(root, "tests/oracle/corpora/cii-generated");
var sources = new (string Name, InvoiceProfile Profile, string File)[]
{
    ("minimum", InvoiceProfiles.Minimum, Path.Combine(root, "eng/out/pdf/files/factur-x-minimum.pdf")),
    ("basic-wl", InvoiceProfiles.BasicWl, Path.Combine(corpus, "zugferd_2p1_BASIC-WL_Einfach.pdf")),
    ("basic", InvoiceProfiles.Basic, Path.Combine(corpus, "zugferd_2p1_BASIC_Einfach.pdf")),
    ("en16931", InvoiceProfiles.En16931, Path.Combine(generated, "simple.xml")),
    ("extended", InvoiceProfiles.Extended, Path.Combine(corpus, "zugferd_2p1_EXTENDED_Rechnungskorrektur.pdf")),
    ("xrechnung", InvoiceProfiles.XRechnung, Path.Combine(generated, "xrechnung-simple.xml"))
};
if (!InvoiceProfiles.All.ToHashSet().SetEquals(sources.Select(s => s.Profile)))
    throw new InvalidOperationException("Profile sources must cover every Raitung profile.");
var cen = CenRules.FromDirectory(Path.Combine(root, ".tools/rules/cen-1.3.16"));
if (cen.CiiVersion != CenRules.TestedVersion) throw new InvalidOperationException("Incorrect CII CEN rule digest.");
var validator = new InvoiceValidator(new InvoiceValidatorOptions { CenRules = cen });
var options = new HybridPdfOptions { Timestamp = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero) };
using var manifest = File.CreateText(Path.Combine(output, "manifest.tsv"));
foreach (var (name, profile, sourcePath) in sources)
{
    var source = File.ReadAllBytes(sourcePath);
    var xml = Path.GetExtension(sourcePath) == ".pdf" ? HybridPdf.Extract(source)!.Xml.ToArray() : source;
    var doc = HybridPdf.Create(carrier, xml, options);
    var attachment = HybridPdf.Extract(doc);
    if (attachment?.FileName != profile.FacturXFileName || !attachment.IsAssociatedFile ||
        attachment.Relationship.ToString() != profile.FacturXRelationship || !xml.AsSpan().SequenceEqual(attachment.Xml.Span))
        throw new InvalidDataException($"Profile metadata or XML mismatch for {name}");
    var xmlReport = validator.Validate(attachment.Xml.ToArray());
    var pdfReport = validator.ValidatePdf(doc);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        name, source = Path.GetFileName(sourcePath), sourceSha256 = Hash(source), xmlSha256 = Hash(xml),
        pdfSha256 = Hash(doc), xml = xmlReport.Status.ToString(), pdf = pdfReport.Status.ToString(),
        rules = xmlReport.RuleSets.Select(r => r.ToString()).ToArray(), findings = xmlReport.Findings.Count
    }));
    if (xmlReport.Status != ValidationStatus.Valid || pdfReport.Status != ValidationStatus.Valid)
        throw new InvalidDataException(string.Join("\n", xmlReport.Findings.Select(f => f.Message)));
    File.WriteAllBytes(Path.Combine(output, name + ".pdf"), doc);
    manifest.WriteLine($"{name}.pdf\tvalid\t");
}

static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
