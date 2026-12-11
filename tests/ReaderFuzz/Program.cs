using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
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
long? writeCase = null;
string? minimizeInput = null, output = null;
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
            case "--write-case": writeCase = long.Parse(args[++i], CultureInfo.InvariantCulture); output = args[++i]; break;
            case "--minimize": (minimizeInput, output) = (args[++i], args[++i]); break;
            case "--list-seeds": listSeeds = true; break;
            default: return Usage();
        }
}
catch (Exception error) when (error is FormatException or OverflowException or IndexOutOfRangeException) { return Usage(); }
if (first < 0 || cases < 0 || writeCase < 0 || (cases > 0 && first > long.MaxValue - (cases - 1)) ||
    !double.IsFinite(timeLimit) || timeLimit <= 0) return Usage();

var watchdogLock = new object();
ActiveCase? active = null;
string progressPath = Path.Combine(artifacts, "current-case.txt");
var seeds = FuzzSeed.Load(fixtures, MaximumSeedBytes, out var replayOnly);
string digest = FuzzSeed.Digest(seeds);
if (writeCase is long indexToWrite)
{
    File.WriteAllBytes(output!, FuzzMutator.Create(seeds, runSeed, indexToWrite, out var source));
    Console.WriteLine($"Wrote case {writeCase} of seed {runSeed}, derived from {source.Name}, to {output}.");
    return 0;
}
if (minimizeInput is not null) return OnFuzzThread(() => Minimize(minimizeInput, output!));
if (listSeeds) return OnFuzzThread(ListSeeds);

Directory.CreateDirectory(artifacts);
if (File.Exists(progressPath))
{
    string previousMarker = File.ReadAllText(progressPath);
    string[] previous = previousMarker.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    byte[]? crashedInput = null;
    string? artifactId = null, label = null;
    if (previous is [("replay-memory" or "replay-stream") and var mode, var hash])
    {
        foreach (var seed in ReplaySeeds())
            if (InputHash(seed.Bytes) == hash)
            {
                crashedInput = seed.Bytes;
                artifactId = $"{mode}-{hash}";
                label = $"{mode} of {seed.Name}";
                break;
            }
    }
    else if (previous is [var seedText, var indexText, var previousDigest] && previousDigest == digest &&
             ulong.TryParse(seedText, CultureInfo.InvariantCulture, out ulong previousSeed) &&
             long.TryParse(indexText, CultureInfo.InvariantCulture, out long previousIndex) && previousIndex >= 0)
    {
        artifactId = FormattableString.Invariant($"{previousSeed}-{previousIndex}");
        // Older runs left a space-terminated marker even after saving a timeout.
        if (!previousMarker.EndsWith(' ') || !File.Exists(Path.Combine(artifacts, $"hang-{artifactId}.pdf")))
        {
            crashedInput = FuzzMutator.Create(seeds, previousSeed, previousIndex, out _);
            label = $"case {previousIndex} of seed {previousSeed}";
        }
    }
    if (crashedInput is not null)
    {
        string crash = Path.Combine(artifacts, $"crash-{artifactId}.pdf");
        File.WriteAllBytes(crash, crashedInput);
        File.Delete(progressPath);
        Console.Error.WriteLine($"The previous run stopped inside {label}. Its input is {crash}.");
        Console.Error.WriteLine("Treat a crash or hang as a possible vulnerability and follow SECURITY.md before sharing the file.");
        return 3;
    }
    File.Delete(progressPath);
}

var report = new StringBuilder();
var defects = new SortedDictionary<string, string>(StringComparer.Ordinal);
var tally = new FuzzTally();

int result = OnFuzzThread(() =>
{
    // Unchanged seeds first. This also replays every retained regression case.
    using var progress = new FileStream(progressPath, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete);
    int regressions = 0;
    foreach (var seed in ReplaySeeds())
    {
        if (FuzzSeed.IsRegression(seed.Name)) regressions++;
        string hash = InputHash(seed.Bytes);
        foreach (bool fromStream in new[] { false, true })
        {
            string mode = fromStream ? "replay-stream" : "replay-memory";
            Check(progress, seed.Bytes, fromStream, new FuzzTally(), $"{mode} of {seed.Name}", $"{mode}-{hash}", $"{mode} {hash}");
        }
    }
    report.Append(CultureInfo.InvariantCulture, $"Seeds: {seeds.Count} files up to {MaximumSeedBytes} bytes, SHA-256 {digest}\n");
    report.Append(CultureInfo.InvariantCulture, $"Regression cases replayed: {regressions}\n");

    for (long offset = 0; offset < cases; offset++)
    {
        long index = first + offset;
        byte[] input = FuzzMutator.Create(seeds, runSeed, index, out _);
        Check(progress, input, (index & 7) == 7, tally, $"case {index} of seed {runSeed}",
            FormattableString.Invariant($"{runSeed}-{index}"), FormattableString.Invariant($"{runSeed} {index} {digest}"));
    }
    return 0;
});
if (result != 0) return result;
File.Delete(progressPath);

if (cases == 0) report.Append(CultureInfo.InvariantCulture, $"Run seed {runSeed}, no mutation cases\n\n");
else report.Append(CultureInfo.InvariantCulture, $"Run seed {runSeed}, cases {first} to {first + (cases - 1)}\n\n");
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

IEnumerable<(string Name, byte[] Bytes)> ReplaySeeds()
{
    foreach (var seed in seeds) yield return (seed.Name, seed.Bytes);
    foreach (var name in replayOnly) yield return (name, File.ReadAllBytes(Path.Combine(fixtures, name)));
}

static string InputHash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

void Check(FileStream progress, byte[] input, bool fromStream, FuzzTally counts, string label, string artifactId, string marker)
{
    progress.Write(Encoding.ASCII.GetBytes(marker));
    progress.Flush();
    lock (watchdogLock) active = new ActiveCase(label, artifactId, input, Stopwatch.GetTimestamp());
    try { FuzzTarget.Run(input, fromStream, counts); }
    catch (FuzzDefect defect)
    {
        if (!defects.ContainsKey(defect.Signature))
        {
            string path = Path.Combine(artifacts, $"defect-{defects.Count + 1}.pdf");
            File.WriteAllBytes(path, input);
            defects[defect.Signature] = $"first in {label}, saved as {path}";
            Console.Error.WriteLine($"Defect in {label}: {defect.Message}");
        }
    }
    lock (watchdogLock)
    {
        CheckTimeout();
        active = null;
    }
    progress.SetLength(0);
}

// Cases run on a thread with a fixed stack, so recursion limits behave alike on every platform.
// The calling thread watches for a case that exceeds the time limit, which the fuzz thread cannot interrupt.
int OnFuzzThread(Func<int> work)
{
    int code = 0;
    var thread = new Thread(() => code = work(), ThreadStackBytes);
    thread.Start();
    while (!thread.Join(250))
        lock (watchdogLock) CheckTimeout();
    return code;
}

// Both callers hold the lock so the watchdog saves the input whose elapsed time it observed.
void CheckTimeout()
{
    if (active is null || Stopwatch.GetElapsedTime(active.Started).TotalSeconds <= timeLimit) return;
    string path = Path.Combine(artifacts, $"hang-{active.ArtifactId}.pdf");
    File.WriteAllBytes(path, active.Input);
    File.Delete(progressPath);
    Console.Error.WriteLine($"{active.Label} ran longer than {timeLimit} s. Its input is {path}.");
    Console.Error.WriteLine("Treat a hang as a possible vulnerability and follow SECURITY.md before sharing the file.");
    Environment.Exit(4);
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

internal sealed record ActiveCase(string Label, string ArtifactId, byte[] Input, long Started);
