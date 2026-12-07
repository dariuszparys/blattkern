using System.Security.Cryptography;
using System.Text.Json;
using Blattkern;
using Blattkern.Pilot;
using Raitung.Cii;
using Raitung.CodeLists;
using Raitung.Pdf;
using Raitung.Validation;

if (args is not [var root, var output]) throw new ArgumentException("Supply the repository root and output directory.");
string fixtures = Path.Combine(root, "pilot", "fixtures");
byte[] carrier = File.ReadAllBytes(Path.Combine(fixtures, "carrier.pdf"));
byte[] invoice = File.ReadAllBytes(Path.Combine(fixtures, "factur-x.xml"));
Require(Convert.ToHexString(SHA256.HashData(carrier)) == RaitungPilot.CarrierHash &&
        Convert.ToHexString(SHA256.HashData(invoice)) == RaitungPilot.InvoiceHash, "Unexpected pilot input.");
var options = new HybridPdfOptions { Timestamp = RaitungPilot.PilotTime };
byte[] upstream = HybridPdf.Create(carrier, invoice, options);
Require(upstream.AsSpan().SequenceEqual(RaitungPilot.Create(carrier, invoice, options)), "Default route changed.");
byte[] result = RaitungPilot.Create(carrier, invoice, options, enablePilot: true);
Require(result.AsSpan().StartsWith(carrier) && !result.AsSpan().SequenceEqual(upstream), "Expected a distinct incremental update.");
Require(result.AsSpan().SequenceEqual(RaitungPilot.Create(carrier, invoice, options, true)), "Output is not repeatable.");
Require(RaitungPilot.Extract(carrier, out bool carrierCovered, true) is null && carrierCovered &&
        HybridPdf.Extract(carrier) is null, "Empty carrier selection.");
Require(Equivalent(RaitungPilot.Extract(upstream, out bool otherCovered, true), HybridPdf.Extract(upstream)) &&
        !otherCovered, "An uncovered, readable hybrid must use Raitung.");
try
{
    RaitungPilot.Create(result, invoice, options, true);
    throw new InvalidDataException("A second invoice was accepted.");
}
catch (HybridPdfException ex) when (ex.Problems.Any(p => p.Kind == PdfProblemKind.AlreadyHybridInvoice)) { }

foreach (string path in Directory.EnumerateFiles(Path.Combine(output, "selection"), "*.pdf"))
{
    byte[] sample = File.ReadAllBytes(path);
    var match = RaitungPilot.ExtractCandidate(sample);
    Require(match is not null && Equivalent(HybridPdf.Extract(sample), match), $"Selection differs for {Path.GetFileName(path)}.");
}
var independent = HybridPdf.Extract(result);
Require(Equivalent(independent, RaitungPilot.Extract(result, out bool defaultPilot)) && !defaultPilot,
    "Default extraction route changed.");
Require(Equivalent(independent, RaitungPilot.Extract(result, out bool resultCovered, true)) && resultCovered && independent is
    { FileName: "factur-x.xml", Relationship: AttachmentRelationship.Alternative, IsAssociatedFile: true },
    "Independent extraction or registration differs.");
byte[] extracted = independent!.Xml.ToArray();
Require(extracted.AsSpan().SequenceEqual(invoice), "Extracted XML differs.");
using (var document = PdfDocument.Open(result))
{
    var entry = document.ListAttachments().Single();
    using var bytes = new MemoryStream();
    document.CopyAttachmentTo(entry.Handle, bytes);
    Require(bytes.ToArray().AsSpan().SequenceEqual(invoice), "Blattkern extraction differs.");
}

var schema = CiiSchemaValidator.Validate(extracted, InvoiceProfiles.En16931);
var validation = new InvoiceValidator(new InvoiceValidatorOptions { Scenarios = [ValidationScenarios.FacturXEn16931] }).Validate(extracted);
var consistency = HybridPdf.CheckConsistency(result);
var report = new
{
    profile = validation.Scenario?.Name, specificationIdentifier = validation.SpecificationIdentifier,
    xmlSha256 = Convert.ToHexString(SHA256.HashData(extracted)).ToLowerInvariant(),
    xsdValid = schema.IsValid, schemaIssues = schema.Issues.Select(i => i.ToString()),
    status = validation.Status.ToString(),
    ruleSets = validation.RuleSets.Select(r => new { r.Name, r.Version, state = r.State.ToString() }),
    findings = validation.Findings.Select(f => f.ToString()), notices = validation.Notices,
    visibleText = consistency.Status.ToString(), comparedFields = consistency.Checks.Count,
    visibleFindings = consistency.Findings.Select(f => new { f.Term, outcome = f.Outcome.ToString() })
};
File.WriteAllText(Path.Combine(output, "invoice-validation.json"),
    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
Require(schema.IsValid && validation.Scenario == ValidationScenarios.FacturXEn16931 && validation.IsValid &&
    validation.RuleSets.Count > 0 && validation.RuleSets.All(r => r.State == RuleSetState.Completed),
    $"Invoice failed XSD/business validation: {validation}.");
Require(consistency.IsConsistent, $"Raitung visible-text result: {consistency.Status}.");
File.WriteAllBytes(Path.Combine(output, "invoice.pdf"), result);
Console.WriteLine($"{validation}; visible comparison {consistency.Status}.");

static bool Equivalent(EmbeddedInvoice? left, EmbeddedInvoice? right) => left is null ? right is null :
    right is not null && left.FileName == right.FileName && left.Relationship == right.Relationship &&
    left.IsAssociatedFile == right.IsAssociatedFile && left.Xml.Span.SequenceEqual(right.Xml.Span);

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}
