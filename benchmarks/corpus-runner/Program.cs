using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blattkern;
using Blattkern.Pilot;
using Raitung.Pdf;

internal static class Program
{
    private const int WarmupBatches = 2;
    private static readonly (string Operation, string Implementation)[] Cases =
        [("extract", "blattkern"), ("extract", "raitung"), ("list", "blattkern"), ("append", "blattkern")];

    public static int Main(string[] args)
    {
#if DEBUG
        Console.Error.WriteLine("The corpus benchmark requires a Release build.");
        return 2;
#else
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int samples = 15;
        if (args.Length is < 2 or > 3 || (args.Length == 3 && !int.TryParse(args[2], out samples)) ||
            samples < 15 || samples % 2 == 0 || !RuntimeFeature.IsDynamicCodeCompiled)
        {
            Console.Error.WriteLine("Usage (Release JIT): CorpusRunner <manifest.json> <raw.csv> [odd-samples>=15]");
            return 2;
        }
        Console.Error.WriteLine($"runtime={RuntimeInformation.FrameworkDescription} arch={RuntimeInformation.ProcessArchitecture} " +
            $"server_gc={GCSettings.IsServerGC} stopwatch_frequency_hz={Stopwatch.Frequency} " +
            $"samples={samples} warmup_batches={WarmupBatches}");
        string manifestPath = Path.GetFullPath(args[0]);
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        if (manifest is not { SchemaVersion: 1, Fixtures.Length: > 0 } ||
            manifest.Fixtures.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() != manifest.Fixtures.Length)
            throw new InvalidDataException("Expected a version 1 corpus manifest with unique fixture IDs.");

        using var csv = new StreamWriter(args[1], append: false, new UTF8Encoding(false));
        csv.WriteLine("fixture,operation,implementation,sample,operations,stopwatch_frequency_hz,elapsed_ticks,managed_bytes,status,error");
        bool passed = true;
        for (int i = 0; i < manifest.Fixtures.Length; i++)
        {
            var fixture = manifest.Fixtures[i];
            Console.Error.WriteLine($"fixture={fixture.Id} operations_per_sample={fixture.OperationsPerSample}");
            passed &= RunFixture(fixture, Path.GetDirectoryName(manifestPath)!, i, samples, csv);
            csv.Flush();
        }
        return passed ? 0 : 1;
#endif
    }

    private static bool RunFixture(Fixture fixture, string directory, int ordinal, int samples, StreamWriter csv)
    {
        FixtureRun run;
        try { run = new FixtureRun(fixture, directory); }
        catch (Exception ex)
        {
            var failed = new Batch(0, 0, 0, $"fixture load: {Describe(ex)}");
            for (int sample = 1; sample <= samples; sample++)
                foreach (var item in Cases) WriteRow(csv, fixture.Id, item, sample, failed);
            return false;
        }

        bool passed = true;
        var warmupErrors = new string?[Cases.Length];
        // Keep the paired comparison together. The standalone workloads have different outputs and costs.
        void RunPhase(int firstCase, int caseCount)
        {
            for (int sample = 1 - WarmupBatches; sample <= samples; sample++)
            {
                bool measured = sample > 0;
                bool reverse = caseCount == 2 && ((sample + ordinal) & 1) != 0;
                for (int slot = 0; slot < caseCount; slot++)
                {
                    int which = firstCase + (reverse ? caseCount - 1 - slot : slot);
                    Batch result = run.Run(which, measured);
                    if (!measured)
                    {
                        if (result.Error != null) warmupErrors[which] ??= "warmup: " + result.Error;
                        continue;
                    }
                    if (warmupErrors[which] is { } warmup)
                        result = result with { Error = result.Error == null ? warmup : warmup + " | measured: " + result.Error };
                    passed &= result.Error == null;
                    WriteRow(csv, fixture.Id, Cases[which], sample, result);
                }
            }
        }
        RunPhase(0, 2);
        RunPhase(2, 1);
        RunPhase(3, 1);
        return passed;
    }

    private static void WriteRow(StreamWriter csv, string id, (string Operation, string Implementation) item,
        int sample, Batch batch)
    {
        string status = batch.Error == null ? "ok" : "error";
        csv.WriteLine($"{Quote(id)},{item.Operation},{item.Implementation},{sample},{batch.Completed}," +
            $"{Stopwatch.Frequency},{batch.Ticks},{batch.Bytes},{status},{Quote(batch.Error ?? "")}");
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    internal static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";
}

internal sealed record Manifest(int SchemaVersion, Fixture[] Fixtures);
internal sealed class Fixture
{
    public required string Id { get; init; }
    public required string Path { get; init; }
    public required int PdfBytes { get; init; }
    public required string PdfSha256 { get; init; }
    public required string InvoiceName { get; init; }
    public required int InvoiceBytes { get; init; }
    public required string InvoiceSha256 { get; init; }
    public required bool InvoiceAssociated { get; init; }
    public required string? InvoiceRelationship { get; init; }
    public required int AttachmentCount { get; init; }
    public required string[] ExpectedDisplayNames { get; init; }
    public required int OperationsPerSample { get; init; }
}

internal readonly record struct Batch(int Completed, long Ticks, long Bytes, string? Error);

internal sealed class FixtureRun
{
    private const string NewName = "benchmark-note.txt";
    private static readonly byte[] NewPayload = "Blattkern corpus append benchmark.\n"u8.ToArray();
    private static readonly byte[] NewHash = SHA256.HashData(NewPayload);
    private readonly Fixture fixture;
    private readonly byte[] input;
    private readonly byte[] invoiceHash;
    private byte[]? firstAppendHash;

    public FixtureRun(Fixture fixture, string directory)
    {
        this.fixture = fixture;
        if (fixture.OperationsPerSample < 1 || fixture.AttachmentCount != fixture.ExpectedDisplayNames.Length ||
            fixture.ExpectedDisplayNames.Contains(NewName, StringComparer.Ordinal))
            throw new InvalidDataException("Invalid fixture batch size, attachment list or reserved append name.");
        input = File.ReadAllBytes(Path.Combine(directory, fixture.Path));
        invoiceHash = Convert.FromHexString(fixture.InvoiceSha256);
        if (invoiceHash.Length != SHA256.HashSizeInBytes || input.Length != fixture.PdfBytes ||
            !HashMatches(input, Convert.FromHexString(fixture.PdfSha256)))
            throw new InvalidDataException("Input size or SHA-256 disagrees with the frozen manifest.");
    }

    public Batch Run(int which, bool measured)
    {
        try
        {
            return which switch
            {
                0 => Measure(_ => RaitungPilot.ExtractCandidate(input), VerifyInvoice, measured),
                1 => Measure(_ => HybridPdf.Extract(input), VerifyInvoice, measured),
                2 => List(measured),
                3 => Measure(_ => Append(), VerifyAppend, measured),
                _ => throw new ArgumentOutOfRangeException(nameof(which))
            };
        }
        catch (Exception ex) { return new Batch(0, 0, 0, Program.Describe(ex)); }
    }

    private Batch Measure<T>(Func<int, T> operation, Action<T> verify, bool measured)
    {
        var outputs = new T[fixture.OperationsPerSample];
        int completed = 0;
        Exception? failure = null;
        long allocated = measured ? GC.GetAllocatedBytesForCurrentThread() : 0;
        long start = measured ? Stopwatch.GetTimestamp() : 0;
        try
        {
            for (; completed < outputs.Length; completed++)
                outputs[completed] = operation(completed);
        }
        catch (Exception ex) { failure = ex; }
        long ticks = measured ? Stopwatch.GetTimestamp() - start : 0;
        long bytes = measured ? GC.GetAllocatedBytesForCurrentThread() - allocated : 0;

        string? error = failure == null ? null : $"call {completed + 1}: {Program.Describe(failure)}";
        for (int i = 0; i < completed; i++)
        {
            try { verify(outputs[i]); }
            catch (Exception ex) { error ??= $"verification {i + 1}: {Program.Describe(ex)}"; }
        }
        return new Batch(completed, ticks, bytes, error);
    }

    private Batch List(bool measured)
    {
        // The first list on each newly opened document measures discovery before the cache is populated.
        var documents = new PdfDocument[fixture.OperationsPerSample];
        try
        {
            for (int i = 0; i < documents.Length; i++) documents[i] = PdfDocument.Open(input);
            return Measure(i => documents[i].ListAttachments(), VerifyList, measured);
        }
        finally { foreach (var document in documents) document?.Dispose(); }
    }

    private static bool HashMatches(ReadOnlySpan<byte> content, ReadOnlySpan<byte> expected) =>
        SHA256.HashData(content).AsSpan().SequenceEqual(expected);

    private void VerifyInvoice(EmbeddedInvoice? result)
    {
        if (result == null || result.FileName != fixture.InvoiceName || result.IsAssociatedFile != fixture.InvoiceAssociated ||
            result.Relationship?.ToString() != fixture.InvoiceRelationship || result.Xml.Length != fixture.InvoiceBytes ||
            !HashMatches(result.Xml.Span, invoiceHash))
            throw new InvalidDataException("Selected invoice, association, length or SHA-256 disagrees with the manifest.");
    }

    private void VerifyList(IReadOnlyList<PdfAttachment> files)
    {
        if (files.Count != fixture.AttachmentCount || !files.Select(f => f.DisplayName).SequenceEqual(fixture.ExpectedDisplayNames))
            throw new InvalidDataException("Ordered attachment descriptors disagree with the manifest.");
    }

    private ReadOnlyMemory<byte> Append()
    {
        using var pdf = PdfDocument.Open(input);
        using var payload = new MemoryStream(NewPayload, writable: false);
        using var output = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest(NewName, "text/plain", payload, payload.Length), output);
        return output.GetBuffer().AsMemory(0, checked((int)output.Length));
    }

    private void VerifyAppend(ReadOnlyMemory<byte> output)
    {
        if (output.Length <= input.Length || !output.Span.StartsWith(input))
            throw new InvalidDataException("Incremental output did not preserve the exact input prefix.");
        byte[] digest = SHA256.HashData(output.Span);
        firstAppendHash ??= digest;
        if (!digest.AsSpan().SequenceEqual(firstAppendHash))
            throw new InvalidDataException("Repeating the append changed the whole-PDF digest.");

        VerifyInvoice(RaitungPilot.ExtractCandidate(output.ToArray()));
        using var reopened = PdfDocument.Open(output);
        var files = reopened.ListAttachments();
        var added = files.Single(f => f.DisplayName == NewName);
        VerifyList(files.Where(f => f != added).ToArray());
        if (added.Sources != PdfAttachmentSources.EmbeddedFiles || added.FileName != NewName ||
            added.MediaType != "text/plain" || added.DeclaredSize != NewPayload.Length ||
            added.NameTreeKeys.Count != 1 || added.NameTreeKeys[0].Text != NewName)
            throw new InvalidDataException("Appended Filespec or name-tree entry changed.");
        using var payload = new MemoryStream();
        reopened.CopyAttachmentTo(added.Handle, payload);
        if (payload.Length != NewPayload.Length || !HashMatches(payload.GetBuffer().AsSpan(0, NewPayload.Length), NewHash))
            throw new InvalidDataException("New attachment size or SHA-256 changed on reopen.");
    }
}
