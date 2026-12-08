using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Blattkern.Pilot;
using Raitung.Pdf;

string directory = Path.GetFullPath(args[0]);
using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
Console.Error.WriteLine($"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}, server_gc={GCSettings.IsServerGC}");
Console.WriteLine("fixture,sample,original_bytes,open,list,select,new_stream,copy,to_array,result_and_dispose,final_capacity,copy_preallocated");
foreach (var fixture in manifest.RootElement.GetProperty("fixtures").EnumerateArray())
{
    string id = fixture.GetProperty("id").GetString()!;
    if (id is not ("classic" or "near-limit")) continue;
    byte[] input = File.ReadAllBytes(Path.Combine(directory, fixture.GetProperty("path").GetString()!));
    byte[] invoiceHash = Convert.FromHexString(fixture.GetProperty("invoiceSha256").GetString()!);
    int size = fixture.GetProperty("invoiceBytes").GetInt32();
    if (!SHA256.HashData(input).AsSpan().SequenceEqual(Convert.FromHexString(fixture.GetProperty("pdfSha256").GetString()!)))
        throw new InvalidDataException("Input hash mismatch.");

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
        Phase.Mark(7);
        Verify(measured);
        var phases = Enumerable.Range(0, 7).Select(i => Phase.Marks[i + 1] - Phase.Marks[i]).ToArray();
        int capacity = Phase.Capacity;

        // The control allocates its backing array before the first probe to isolate stream growth inside CopyAttachmentTo.
        using var buffer = new MemoryStream(size);
        Phase.Destination = buffer;
        Phase.Mark(0);
        var control = MeasuredPilot.ExtractCandidate(input);
        Phase.Mark(7);
        Phase.Destination = null;
        Verify(control);
        long copyPreallocated = Phase.Marks[5] - Phase.Marks[4];
        if (sample <= 0) continue;
        if (phases.Sum() != originalBytes)
            throw new InvalidDataException($"Instrumented phases do not reconcile with the unmodified extractor for {id}.");
        Console.WriteLine($"{id},{sample},{originalBytes},{string.Join(",", phases)},{capacity},{copyPreallocated}");
    }
}

internal static class Phase
{
    internal static readonly long[] Marks = new long[8];
    internal static int Capacity;
    internal static MemoryStream? Destination;
    internal static void Mark(int i) => Marks[i] = GC.GetAllocatedBytesForCurrentThread();
}
