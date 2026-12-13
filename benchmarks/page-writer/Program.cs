using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blattkern;
using Raitung.Pdf;

internal static class Program
{
    private const int WarmupBatches = 2;
    private const string FontSha256 = "d636e4683231f931eda222d588e944d082bfd3bdba02f928bee461c0f185b251";
    private const string XmlSha256 = "2edac0f68fbbf2bb4262d51c5214420e73908341712d5d924395c7f06430b958";
    // A fixed timestamp makes every hybrid invoice of a workload byte-identical.
    private static readonly HybridPdfOptions Options = new() { Timestamp = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero) };

    public static int Main(string[] args)
    {
#if DEBUG
        Console.Error.WriteLine("The page-writing benchmark requires a Release build.");
        return 2;
#else
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int samples = 31;
        if (args.Length is < 3 or > 4 || (args.Length == 4 && !int.TryParse(args[3], out samples)) ||
            samples < 15 || samples % 2 == 0 || !RuntimeFeature.IsDynamicCodeCompiled)
        {
            Console.Error.WriteLine("Usage (Release JIT): PageWriterBenchmark <font.ttf> <factur-x.xml> <output-directory> [odd-samples>=15]");
            return 2;
        }
        string raitung = RequireRelease(typeof(HybridPdf).Assembly, "1.5.0+02731414de5735b68b3918621029233ea22fd9c0");
        string blattkern = RequireRelease(typeof(PdfDocument).Assembly, "0.5.1+8434af4c18646560e6278f08cb36f3e129f5b60d");
        var writer = typeof(PdfDocumentBuilder).Assembly;
        bool candidate = writer != typeof(PdfDocument).Assembly;
        string pageWriter = writer.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        byte[] font = ReadPinned(args[0], FontSha256);
        byte[] xml = ReadPinned(args[1], XmlSha256);
        string output = Directory.CreateDirectory(args[2]).FullName;
        Console.Error.WriteLine($"runtime={RuntimeInformation.FrameworkDescription} arch={RuntimeInformation.ProcessArchitecture} " +
            $"server_gc={GCSettings.IsServerGC} stopwatch_frequency_hz={Stopwatch.Frequency} " +
            $"samples={samples} warmup_batches={WarmupBatches} raitung_pdf={raitung} blattkern={blattkern} writer={pageWriter}");

        using var csv = new StreamWriter(Path.Combine(output, "raw.csv"), append: false, new UTF8Encoding(false));
        csv.WriteLine("workload,step,sample,operations,stopwatch_frequency_hz,elapsed_ticks,managed_bytes,status,error");
        var facts = new List<object>();
        var runs = new List<WorkloadRun>();
        var modes = new HashSet<(bool Subset, bool Compression)>();
        foreach (var workload in Workload.All)
        {
            Console.Error.WriteLine($"workload={workload.Id} operations_per_sample={workload.OperationsPerSample}");
            var run = new WorkloadRun(workload, font, xml, Options);
            facts.Add(run.CheckAndDescribe(Directory.CreateDirectory(Path.Combine(output, workload.Id)).FullName, out var mode));
            modes.Add(mode);
            runs.Add(run);
        }
        var (subset, compression) = modes.Single();
        if (candidate != (subset || compression))
            throw new InvalidDataException("Unexpected embedding or compression mode for the loaded writer.");

        // Every sample visits all workloads and steps, so drift during the run affects each of them alike.
        bool passed = true;
        for (int sample = 1 - WarmupBatches; sample <= samples; sample++)
        {
            for (int slot = 0; slot < runs.Count; slot++)
                passed &= runs[(slot + sample + WarmupBatches) % runs.Count].MeasureSample(sample, csv);
            csv.Flush();
        }
        var (fontGlyphs, fontTables) = DescribeFont(font);
        var report = new
        {
            raitungPdf = raitung,
            blattkern,
            pageWriter,
            subset,
            compression,
            timestamp = Options.Timestamp,
            font = new { bytes = font.Length, sha256 = FontSha256, glyphs = fontGlyphs, tables = fontTables },
            invoiceXml = new { bytes = xml.Length, sha256 = XmlSha256 },
            workloads = facts
        };
        File.WriteAllText(Path.Combine(output, "outputs.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        return passed ? 0 : 1;
#endif
    }

    internal static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";

    internal static string Hash(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static byte[] ReadPinned(string path, string sha256)
    {
        byte[] content = File.ReadAllBytes(path);
        if (Hash(content) != sha256)
            throw new InvalidDataException($"{path} differs from the pinned input (SHA-256 {sha256}).");
        return content;
    }

    /// <summary>Reads the glyph count and the length of every table from the TrueType table directory.</summary>
    private static (int Glyphs, object[] Tables) DescribeFont(ReadOnlySpan<byte> font)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font[4..]);
        var tables = new List<(string Tag, int Offset, int Bytes)>();
        for (int i = 0; i < count; i++)
        {
            var record = font.Slice(12 + 16 * i, 16);
            tables.Add((Encoding.ASCII.GetString(record[..4]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]),
                (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..])));
        }
        int glyphs = BinaryPrimitives.ReadUInt16BigEndian(font[(tables.Single(table => table.Tag == "maxp").Offset + 4)..]);
        return (glyphs, [.. tables.OrderByDescending(table => table.Bytes).ThenBy(table => table.Tag, StringComparer.Ordinal)
            .Select(table => new { tag = table.Tag.TrimEnd(), bytes = table.Bytes })]);
    }

    // The package version alone does not identify a build. Check the release commit of each loaded assembly.
    private static string RequireRelease(Assembly assembly, string expected)
    {
        var actual = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (actual != expected)
            throw new InvalidDataException($"Loaded {assembly.GetName().Name} {actual}; expected {expected}.");
        return expected;
    }
}

internal readonly record struct Batch(int Completed, long Ticks, long Bytes, string? Error);

internal sealed partial class WorkloadRun(Workload workload, byte[] font, byte[] xml, HybridPdfOptions options)
{
    private static readonly string[] Steps = ["pages", "attach", "end-to-end"];
    private readonly string?[] warmupErrors = new string?[Steps.Length];
    private byte[] carrier = [];
    private byte[] hybrid = [];

    /// <summary>Creates the reference carrier and invoice, runs the handoff checks on them and saves both files.</summary>
    public object CheckAndDescribe(string directory, out (bool Subset, bool Compression) mode)
    {
        carrier = workload.CreatePages(font);
        HandoffChecks.RequireCarrier(carrier, workload.Pages);
        hybrid = HybridPdf.Create(carrier, xml, options);
        if (!hybrid.AsSpan().StartsWith(carrier))
            throw new InvalidDataException("The hybrid invoice does not begin with the unchanged carrier.");
        var (extracted, consistency) = HandoffChecks.RequireInvoice(hybrid, xml, workload.SellerPage, workload.TotalsPage);

        int glyphs, distinctCharacters;
        using (var document = PdfDocument.Open(carrier))
        {
            var drawn = document.ReadPageEvidence().SelectMany(page => page.Glyphs).Select(glyph => glyph.Unicode).ToList();
            glyphs = drawn.Count;
            distinctCharacters = drawn.Distinct(StringComparer.Ordinal).Count();
        }
        var (fontStreamBytes, program, compressed) = MeasureFontStream(carrier);
        mode = (program.Length < font.Length, compressed);
        if (program.Length == 0 || (!mode.Subset && !program.AsSpan().SequenceEqual(font)))
            throw new InvalidDataException("Expected a subset or the complete pinned font program.");
        File.WriteAllBytes(Path.Combine(directory, "carrier.pdf"), carrier);
        File.WriteAllBytes(Path.Combine(directory, "invoice.pdf"), hybrid);
        return new
        {
            id = workload.Id,
            pages = workload.Pages,
            textRuns = workload.TextRuns,
            lines = workload.Lines,
            glyphs,
            distinctCharacters,
            operationsPerSample = workload.OperationsPerSample,
            carrierBytes = carrier.Length,
            carrierSha256 = Program.Hash(carrier),
            fontStreams = 1,
            fontStreamBytes,
            fontProgramBytes = program.Length,
            fontProgramSha256 = Program.Hash(program),
            hybridBytes = hybrid.Length,
            hybridSha256 = Program.Hash(hybrid),
            preflightProblems = 0,
            extractedBytes = extracted.Xml.Length,
            extractedSha256 = Program.Hash(extracted.Xml.Span),
            consistency = consistency.Status.ToString(),
            fields = consistency.Checks.Select(check => new
            {
                term = check.Term, value = check.XmlValue, page = check.Page, outcome = check.Outcome.ToString()
            })
        };
    }

    /// <summary>Runs one batch of each step in rotating order and writes a CSV row per measured batch.</summary>
    public bool MeasureSample(int sample, StreamWriter csv)
    {
        Func<byte[]>[] operations =
        [
            () => workload.CreatePages(font),
            () => HybridPdf.Create(carrier, xml, options),
            () => HybridPdf.Create(workload.CreatePages(font), xml, options),
        ];
        byte[][] expected = [carrier, hybrid, hybrid];
        bool measured = sample > 0;
        bool passed = true;
        for (int slot = 0; slot < Steps.Length; slot++)
        {
            // Rotate the order so that no step always follows the same predecessor. Warm-up samples start below 1.
            int which = (slot + sample + Steps.Length) % Steps.Length;
            Batch result = RunBatch(operations[which], expected[which]);
            if (!measured)
            {
                if (result.Error != null) warmupErrors[which] ??= "warmup: " + result.Error;
                continue;
            }
            if (warmupErrors[which] is { } warmup)
                result = result with { Error = result.Error == null ? warmup : warmup + " | measured: " + result.Error };
            passed &= result.Error == null;
            string status = result.Error == null ? "ok" : "error";
            csv.WriteLine($"{workload.Id},{Steps[which]},{sample},{result.Completed},{Stopwatch.Frequency}," +
                $"{result.Ticks},{result.Bytes},{status},\"{(result.Error ?? "").Replace("\"", "\"\"")}\"");
        }
        return passed;
    }

    private Batch RunBatch(Func<byte[]> operation, byte[] expected)
    {
        var outputs = new byte[workload.OperationsPerSample][];
        int completed = 0;
        Exception? failure = null;
        // Start every batch from a collected heap. Collections triggered by the batch itself stay inside the interval.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        try
        {
            for (; completed < outputs.Length; completed++)
                outputs[completed] = operation();
        }
        catch (Exception ex) { failure = ex; }
        long ticks = Stopwatch.GetTimestamp() - start;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;

        string? error = failure == null ? null : $"call {completed + 1}: {Program.Describe(failure)}";
        for (int i = 0; i < completed; i++)
        {
            // The reference bytes passed the handoff checks, so an identical output passes them too.
            if (!outputs[i].AsSpan().SequenceEqual(expected))
                error ??= $"verification {i + 1}: output differs from the checked reference ({Program.Hash(outputs[i])}).";
        }
        return new Batch(completed, ticks, bytes, error);
    }

    /// <summary>Measure stored bytes and identify the original program outside the timed interval.</summary>
    private static (int StoredBytes, byte[] Program, bool Compressed) MeasureFontStream(byte[] pdf)
    {
        string text = Encoding.Latin1.GetString(pdf);
        var trailer = StartXref().Match(text);
        var table = trailer.Success ? XrefHeader().Match(text, int.Parse(trailer.Groups[1].ValueSpan, CultureInfo.InvariantCulture)) : Match.Empty;
        if (!table.Success)
            throw new InvalidDataException("Expected a classic cross-reference table starting at object 0.");
        int firstRow = table.Index + table.Length;
        int number = FontProgramReference().Matches(text).Select(m =>
            int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)).Distinct().Single();
        int offset = int.Parse(text.AsSpan(firstRow + 20 * number, 10), CultureInfo.InvariantCulture);
        var header = new Regex($@"\G{number} 0 obj\n<< /Length (\d+) /Length1 (\d+)( /Filter /FlateDecode)? >>\nstream\n")
            .Match(text, offset);
        if (!header.Success)
            throw new InvalidDataException($"Object {number} is not a font program stream.");
        int stored = int.Parse(header.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
        int decoded = int.Parse(header.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
        bool compressed = header.Groups[3].Success;
        int start = header.Index + header.Length;
        if (!pdf.AsSpan(start + stored).StartsWith("\nendstream\nendobj\n"u8))
            throw new InvalidDataException("Wrong font stream length.");
        using var source = new MemoryStream(pdf, start, stored);
        using var inflater = compressed ? new ZLibStream(source, CompressionMode.Decompress) : null;
        Stream input = inflater is null ? source : inflater;
        byte[] program = new byte[decoded];
        input.ReadExactly(program);
        if (input.ReadByte() != -1) throw new InvalidDataException("Wrong decoded font length.");
        return (stored, program, compressed);
    }

    [GeneratedRegex(@"startxref\n(\d+)\n%%EOF\n\z")]
    private static partial Regex StartXref();

    [GeneratedRegex(@"\Gxref\n0 (\d+)\n")]
    private static partial Regex XrefHeader();

    [GeneratedRegex(@"/FontFile2 (\d+) 0 R")]
    private static partial Regex FontProgramReference();
}
