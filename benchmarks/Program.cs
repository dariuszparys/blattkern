using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Raitung.Pdf;

const int warmupCount = 100;
const int samples = 31;
const int extractionsPerSample = 100;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: RaitungBaseline <input.pdf> <expected-payload.sha256>");
    return 2;
}

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
byte[] pdf = File.ReadAllBytes(args[0]);
string checksumLine = File.ReadAllText(args[1]).Trim();
byte[] expected = Convert.FromHexString(checksumLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0]);
var outputs = new EmbeddedInvoice?[extractionsPerSample];
var measurements = new (long Ticks, long Bytes)[samples];

void Verify(EmbeddedInvoice? result)
{
    if (result?.FileName != "factur-x.xml" || !SHA256.HashData(result.Xml.Span).AsSpan().SequenceEqual(expected))
        throw new InvalidDataException("Invoice filename or payload hash mismatch.");
}

for (int i = 0; i < warmupCount; i++)
    Verify(HybridPdf.Extract(pdf));

for (int sample = 0; sample < samples; sample++)
{
    long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    for (int i = 0; i < outputs.Length; i++)
        outputs[i] = HybridPdf.Extract(pdf);

    long elapsed = Stopwatch.GetTimestamp() - start;
    measurements[sample] = (elapsed, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
    foreach (var output in outputs)
        Verify(output);
    Array.Clear(outputs);
}

Console.WriteLine("sample,operations,stopwatch_frequency_hz,elapsed_ticks,managed_bytes");
for (int i = 0; i < measurements.Length; i++)
{
    var (ticks, bytes) = measurements[i];
    Console.WriteLine($"{i + 1},{extractionsPerSample},{Stopwatch.Frequency},{ticks},{bytes}");
}
return 0;
