using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Blattkern;
using Raitung.Pdf;

if (args is not [var carrierPath, var xmlPath, var outputDirectory])
    throw new ArgumentException("Supply the two-page carrier, matching CII XML and output directory.");

// The candidate can have the same assembly version as the published backend. Check the loaded release commits too.
string raitungVersion = RequireRelease(typeof(HybridPdf).Assembly, "1.2.0+1eb3f5dc7ae48b79b2fa7af55b9239fd7e483666");
string blattkernVersion = RequireRelease(typeof(PdfDocument).Assembly, "0.3.0+0af88714285037cdc7dc6054a578e9cc6c5597a0");
byte[] carrier = File.ReadAllBytes(carrierPath);
byte[] xml = File.ReadAllBytes(xmlPath);
var problems = HybridPdf.Check(carrier);
if (problems.Count != 0)
    throw new InvalidDataException($"Raitung rejected the carrier: {string.Join(", ", problems)}");
using (var document = PdfDocument.Open(carrier))
{
    var pages = document.ReadPageEvidence();
    if (pages.Count != 2)
        throw new InvalidDataException($"Expected two carrier pages, found {pages.Count}.");
    foreach (var page in pages)
    {
        if (page.Error is not null)
            throw new InvalidDataException($"Could not read carrier page {page.Number}: {page.ErrorMessage}");
    }
    if (document.ListAttachments().Count != 0)
        throw new InvalidDataException("The ordinary carrier already has an attachment.");
}

var timestamp = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
byte[] hybrid = HybridPdf.Create(carrier, xml, new HybridPdfOptions { Timestamp = timestamp });
var extracted = HybridPdf.Extract(hybrid);
if (extracted is not { IsAssociatedFile: true, FileName: "factur-x.xml", Relationship: AttachmentRelationship.Alternative }
    || !extracted.Xml.Span.SequenceEqual(xml))
    throw new InvalidDataException("The associated invoice attachment differs from the original CII fixture.");

var expectedPages = new Dictionary<string, int>
{
    ["BT-1"] = 1, ["BT-2"] = 1, ["BT-9"] = 1, ["BT-31"] = 1, ["BT-84"] = 1,
    ["BT-109"] = 2, ["BT-110"] = 2, ["BT-112"] = 2
};
var consistency = HybridPdf.CheckConsistency(hybrid);
foreach (var check in consistency.Checks)
{
    if (!expectedPages.Remove(check.Term, out int page))
        throw new InvalidDataException($"Unexpected visible-field check for {check.Term}.");
    if (check.Outcome != PdfConsistencyOutcome.Found)
        throw new InvalidDataException($"{check.Term} ({check.XmlValue}): {check.Outcome}. {check.Message}");
    if (check.Page != page)
        throw new InvalidDataException($"{check.Term} ({check.XmlValue}) expected on page {page}, found on page {check.Page}.");
}
if (!consistency.IsConsistent || expectedPages.Count != 0)
    throw new InvalidDataException($"Visible comparison {consistency.Status}. Missing checks: {string.Join(", ", expectedPages.Keys)}.");

var report = new
{
    raitungPdf = raitungVersion,
    blattkern = blattkernVersion,
    timestamp,
    carrierSha256 = Convert.ToHexStringLower(SHA256.HashData(carrier)),
    hybridSha256 = Convert.ToHexStringLower(SHA256.HashData(hybrid)),
    preflightProblems = problems.Count,
    extractedBytes = extracted.Xml.Length,
    extractedSha256 = Convert.ToHexStringLower(SHA256.HashData(extracted.Xml.Span)),
    consistency = consistency.Status.ToString(),
    fields = consistency.Checks.Select(check => new
    {
        term = check.Term, value = check.XmlValue, page = check.Page, outcome = check.Outcome.ToString()
    })
};
Directory.CreateDirectory(outputDirectory);
File.WriteAllBytes(Path.Combine(outputDirectory, "invoice.pdf"), hybrid);
File.WriteAllText(Path.Combine(outputDirectory, "handoff.json"),
    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
Console.WriteLine($"Raitung accepted the carrier, recovered {extracted.Xml.Length} XML bytes and matched all {consistency.Checks.Count} fields.");

static string RequireRelease(Assembly assembly, string expected)
{
    var actual = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    if (actual != expected)
        throw new InvalidDataException($"Loaded {assembly.GetName().Name} {actual}; expected {expected}.");
    return expected;
}
