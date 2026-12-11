using System.Diagnostics;
using System.Globalization;
using System.Text;

// A bounded, repeatable mutation fuzz run of the public reader API. See fixtures/fuzz/README.md.
const int MaximumSeedBytes = 100_000;
const int ThreadStackBytes = 1 << 20;

if (args.Length == 0 || args[0].StartsWith('-')) return Usage();
string fixtures = args[0];
ulong runSeed = 1;
long first = 0, cases = 200_000;
double timeLimit = 10;
string artifacts = Path.Combine("artifacts", "fuzz");
string? writeCase = null, minimizeInput = null, output = null;
bool listSeeds = false;
try
{
    for (int i = 1; i < args.Length; i++)
        switch (args[i])
        {
            case "--seed": runSeed = ulong.Parse(args[++i], CultureInfo.InvariantCulture); break;
            case "--first": first = long.Parse(args[++i], CultureInfo.InvariantCulture); break;
            case "--cases": cases = long.Parse(args[++i], CultureInfo.InvariantCulture); break;
            case "--time-limit": timeLimit = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
            case "--artifacts": artifacts = args[++i]; break;
            case "--write-case": (writeCase, output) = (args[++i], args[++i]); break;
            case "--minimize": (minimizeInput, output) = (args[++i], args[++i]); break;
            case "--list-seeds": listSeeds = true; break;
            default: return Usage();
        }
}
catch (Exception error) when (error is FormatException or OverflowException or IndexOutOfRangeException) { return Usage(); }

long currentCase = -1, started = 0;
byte[]? currentInput = null;
var seeds = FuzzSeed.Load(fixtures, MaximumSeedBytes);
string digest = FuzzSeed.Digest(seeds);
if (writeCase is not null)
{
    File.WriteAllBytes(output!, FuzzMutator.Create(seeds, runSeed, long.Parse(writeCase, CultureInfo.InvariantCulture), out var source));
    Console.WriteLine($"Wrote case {writeCase} of seed {runSeed}, derived from {source.Name}, to {output}.");
    return 0;
}
if (minimizeInput is not null) return OnFuzzThread(() => Minimize(minimizeInput, output!));
if (listSeeds) return OnFuzzThread(ListSeeds);

Directory.CreateDirectory(artifacts);
string progressPath = Path.Combine(artifacts, "current-case.txt");
if (File.Exists(progressPath))
{
    // The previous run ended inside a case, for example through a stack overflow that no handler can catch.
    string[] previous = File.ReadAllText(progressPath).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    File.Delete(progressPath);
    // A case that exceeded the time limit was reported and saved when the run ended.
    if (previous.Length == 3 && previous[2] == digest && !File.Exists(Path.Combine(artifacts, $"hang-{previous[0]}-{previous[1]}.pdf")))
    {
        string crash = Path.Combine(artifacts, $"crash-{previous[0]}-{previous[1]}.pdf");
        File.WriteAllBytes(crash, FuzzMutator.Create(seeds, ulong.Parse(previous[0]), long.Parse(previous[1]), out _));
        Console.Error.WriteLine($"The previous run stopped inside case {previous[1]} of seed {previous[0]}. Its input is {crash}.");
        Console.Error.WriteLine("Treat a crash or hang as a possible vulnerability and follow SECURITY.md before sharing the file.");
        return 3;
    }
}

var report = new StringBuilder();
var defects = new SortedDictionary<string, string>(StringComparer.Ordinal);
var tally = new FuzzTally();

int result = OnFuzzThread(() =>
{
    // Unchanged seeds first. This also replays every retained regression case.
    int regressions = 0;
    foreach (var seed in seeds)
    {
        if (seed.Name.StartsWith("fuzz/regressions/", StringComparison.Ordinal)) regressions++;
        foreach (bool fromStream in new[] { false, true })
            Check(seed.Bytes, fromStream, new FuzzTally(), $"unchanged seed {seed.Name}", () => seed.Bytes);
    }
    report.Append(CultureInfo.InvariantCulture, $"Seeds: {seeds.Count} files up to {MaximumSeedBytes} bytes, SHA-256 {digest}\n");
    report.Append(CultureInfo.InvariantCulture, $"Regression cases replayed: {regressions}\n");

    using var progress = new FileStream(progressPath, FileMode.Create, FileAccess.Write, FileShare.Read);
    for (long index = first; index < first + cases; index++)
    {
        byte[] input = FuzzMutator.Create(seeds, runSeed, index, out _);
        progress.Position = 0;
        progress.Write(Encoding.ASCII.GetBytes($"{runSeed} {index} {digest} "));
        progress.Flush();
        currentInput = input;
        Volatile.Write(ref started, Stopwatch.GetTimestamp());
        Volatile.Write(ref currentCase, index);
        Check(input, (index & 7) == 7, tally, $"case {index}", () => input);
        Volatile.Write(ref currentCase, -1);
    }
    return 0;
});
if (result != 0) return result;
File.Delete(progressPath);

report.Append(CultureInfo.InvariantCulture, $"Run seed {runSeed}, cases {first} to {first + cases - 1}\n\n");
report.Append("| Operation | ").AppendJoin(" | ", FuzzTally.Outcomes).Append(" |\n| --- |");
report.Insert(report.Length, " ---: |", FuzzTally.Outcomes.Length).Append('\n');
for (int stage = 0; stage < FuzzTarget.Stages.Length; stage++)
{
    report.Append(CultureInfo.InvariantCulture, $"| `{FuzzTarget.Stages[stage]}` |");
    for (int outcome = 0; outcome < FuzzTally.Outcomes.Length; outcome++)
        report.Append(CultureInfo.InvariantCulture, $" {tally[stage, outcome]} |");
    report.Append('\n');
}
report.Append(CultureInfo.InvariantCulture, $"\nDecoded attachment bytes: {tally.PayloadBytes}. Page glyphs read: {tally.Glyphs}.\n");
report.Append(CultureInfo.InvariantCulture, $"Defects: {defects.Count}\n");
foreach (var (signature, where) in defects) report.Append(CultureInfo.InvariantCulture, $"- {signature} ({where})\n");
Console.Write(report);
File.WriteAllText(Path.Combine(artifacts, "report.md"), report.ToString());
return defects.Count == 0 ? 0 : 1;

void Check(byte[] input, bool fromStream, FuzzTally counts, string label, Func<byte[]> bytes)
{
    try { FuzzTarget.Run(input, fromStream, counts); }
    catch (FuzzDefect defect)
    {
        if (defects.ContainsKey(defect.Signature)) return;
        string path = Path.Combine(artifacts, $"defect-{defects.Count + 1}.pdf");
        File.WriteAllBytes(path, bytes());
        defects[defect.Signature] = $"first in {label}, saved as {path}";
        Console.Error.WriteLine($"Defect in {label}: {defect.Message}");
    }
}

// Cases run on a thread with a fixed stack, so recursion limits behave alike on every platform.
// The calling thread watches for a case that exceeds the time limit, which the fuzz thread cannot interrupt.
int OnFuzzThread(Func<int> work)
{
    int code = 0;
    var thread = new Thread(() => code = work(), ThreadStackBytes);
    thread.Start();
    while (!thread.Join(250))
    {
        long index = Volatile.Read(ref currentCase);
        if (index < 0 || Stopwatch.GetElapsedTime(Volatile.Read(ref started)).TotalSeconds < timeLimit) continue;
        if (index != Volatile.Read(ref currentCase)) continue;
        string path = Path.Combine(artifacts, $"hang-{runSeed}-{index}.pdf");
        File.WriteAllBytes(path, currentInput!);
        Console.Error.WriteLine($"Case {index} of seed {runSeed} ran longer than {timeLimit} s. Its input is {path}.");
        Console.Error.WriteLine("Treat a hang as a possible vulnerability and follow SECURITY.md before sharing the file.");
        Environment.Exit(4);
    }
    return code;
}

// Shows what each unchanged seed reaches, and which mutations apply to it.
int ListSeeds()
{
    Console.WriteLine("| Seed | Bytes | Offsets adjustable | Recodable streams | Refusals when unchanged |");
    Console.WriteLine("| --- | ---: | --- | ---: | --- |");
    foreach (var seed in seeds)
    {
        var counts = new FuzzTally();
        FuzzTarget.Run(seed.Bytes, fromStream: false, counts);
        var refusals = new List<string>();
        for (int stage = 0; stage < FuzzTarget.Stages.Length; stage++)
            for (int outcome = 1; outcome < FuzzTally.Outcomes.Length; outcome++)
                if (counts[stage, outcome] > 0) refusals.Add($"{FuzzTarget.Stages[stage]}: {FuzzTally.Outcomes[outcome]}");
        Console.WriteLine($"| `{seed.Name}` | {seed.Bytes.Length} | {(seed.ClassicXref ? "yes" : "no")} | {seed.Streams.Length} | {string.Join(", ", refusals)} |");
    }
    return 0;
}

// Removes chunks while the input still triggers the same defect, to keep a regression case small.
int Minimize(string input, string destination)
{
    byte[] data = File.ReadAllBytes(input);
    string? Signature(byte[] candidate)
    {
        foreach (bool fromStream in new[] { false, true })
            try { FuzzTarget.Run(candidate, fromStream, new FuzzTally()); }
            catch (FuzzDefect defect) { return defect.Signature; }
        return null;
    }

    string? wanted = Signature(data);
    if (wanted is null)
    {
        Console.Error.WriteLine("The input does not trigger a defect.");
        return 1;
    }
    for (int chunk = data.Length / 2; chunk >= 1; chunk /= 2)
        for (int offset = 0; offset + chunk <= data.Length;)
        {
            byte[] candidate = [.. data.AsSpan(0, offset), .. data.AsSpan(offset + chunk)];
            if (Signature(candidate) == wanted) data = candidate;
            else offset += chunk;
        }
    File.WriteAllBytes(destination, data);
    Console.WriteLine($"Wrote {data.Length} bytes that still trigger “{wanted}” to {destination}.");
    return 0;
}

static int Usage()
{
    Console.Error.WriteLine("Usage: ReaderFuzz <fixtures-directory> [--seed N] [--first N] [--cases N] [--time-limit SECONDS] [--artifacts DIR]");
    Console.Error.WriteLine("       ReaderFuzz <fixtures-directory> [--seed N] --write-case INDEX <output.pdf>");
    Console.Error.WriteLine("       ReaderFuzz <fixtures-directory> --minimize <input.pdf> <output.pdf>");
    Console.Error.WriteLine("       ReaderFuzz <fixtures-directory> --list-seeds");
    return 2;
}
