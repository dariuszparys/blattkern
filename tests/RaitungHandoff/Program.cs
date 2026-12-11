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
HandoffChecks.RequireCarrier(carrier, pageCount: 2);

var timestamp = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
byte[] hybrid = HybridPdf.Create(carrier, xml, new HybridPdfOptions { Timestamp = timestamp });
var (extracted, consistency) = HandoffChecks.RequireInvoice(hybrid, xml, sellerPage: 1, totalsPage: 2);

var report = new
{
    raitungPdf = raitungVersion,
    blattkern = blattkernVersion,
    timestamp,
    carrierSha256 = Convert.ToHexStringLower(SHA256.HashData(carrier)),
    hybridSha256 = Convert.ToHexStringLower(SHA256.HashData(hybrid)),
    preflightProblems = 0,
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
