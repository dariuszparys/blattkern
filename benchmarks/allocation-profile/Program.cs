using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Blattkern.Pilot;
using Raitung.Pdf;

string directory = Path.GetFullPath(args[0]);
using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
Console.Error.WriteLine($"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}, server_gc={GCSettings.IsServerGC}");
Console.WriteLine("fixture,sample,original_bytes,open,list,select,read_owned,result_and_dispose");
var fixtures = manifest.RootElement.GetProperty("fixtures").EnumerateArray().ToArray();
foreach (string id in new[] { "classic", "near-limit" })
{
    var fixture = fixtures.Single(entry => entry.GetProperty("id").GetString() == id);
    byte[] input = File.ReadAllBytes(Path.Combine(directory, fixture.GetProperty("path").GetString()!));
    byte[] invoiceHash = Convert.FromHexString(fixture.GetProperty("invoiceSha256").GetString()!);
    int size = fixture.GetProperty("invoiceBytes").GetInt32();
    if (input.Length != fixture.GetProperty("pdfBytes").GetInt32() ||
        !SHA256.HashData(input).AsSpan().SequenceEqual(Convert.FromHexString(fixture.GetProperty("pdfSha256").GetString()!)))
        throw new InvalidDataException("Input size or hash mismatch.");

    void Verify(EmbeddedInvoice? invoice)
    {
        if (invoice?.Xml.Length != size || !SHA256.HashData(invoice.Xml.Span).AsSpan().SequenceEqual(invoiceHash))
            throw new InvalidDataException("Extracted invoice size or hash mismatch.");
    }

    for (int sample = -1; sample <= 9; sample++)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        var original = RaitungPilot.ExtractCandidate(input);
        long originalBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Verify(original);

        Phase.Mark(0);
        var measured = MeasuredPilot.ExtractCandidate(input);
        Phase.Mark(5);
        Verify(measured);
        var phases = Enumerable.Range(0, 5).Select(i => Phase.Marks[i + 1] - Phase.Marks[i]).ToArray();
        if (sample == 9)
        {
            // Both documents have been disposed. Reusing the caller's PDF buffer must not change either invoice.
            Array.Clear(input);
            Verify(original);
            Verify(measured);
        }
        if (sample <= 0) continue;
        if (phases.Sum() != originalBytes)
            throw new InvalidDataException($"Instrumented phases do not reconcile with the unmodified extractor for {id}.");
        Console.WriteLine($"{id},{sample},{originalBytes},{string.Join(",", phases)}");
    }
}

internal static class Phase
{
    internal static readonly long[] Marks = new long[6];
    internal static void Mark(int i) => Marks[i] = GC.GetAllocatedBytesForCurrentThread();
}
