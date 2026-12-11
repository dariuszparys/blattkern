using System.Text.Json;

// Runs every corpus fixture through the public reader API and compares the outcome with the published results.
if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--write"))
{
    Console.Error.WriteLine("Usage: CorpusChecks <corpus-directory> [--write]");
    return 2;
}

string root = args[0];
using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "manifest.json")));
var results = new List<FixtureResult>();
foreach (var fixture in manifest.RootElement.GetProperty("fixtures").EnumerateArray())
    results.Add(CorpusRun.Run(root, fixture));

string report = CorpusReport.Render(results);
string published = Path.Combine(root, "RESULTS.md");
Console.WriteLine(CorpusReport.Summary(results));
if (args.Length == 2)
{
    File.WriteAllText(published, report);
    Console.WriteLine($"Wrote {published}.");
    return 0;
}

string[] expected = File.Exists(published) ? File.ReadAllText(published).ReplaceLineEndings("\n").Split('\n') : [];
string[] observed = report.Split('\n');
if (expected.AsSpan().SequenceEqual(observed))
{
    Console.WriteLine($"The results match {published}.");
    return 0;
}

Console.Error.WriteLine($"The results differ from {published}. Review them, then rerun with --write.");
for (int i = 0; i < Math.Max(expected.Length, observed.Length); i++)
{
    string? before = i < expected.Length ? expected[i] : null, after = i < observed.Length ? observed[i] : null;
    if (before == after) continue;
    if (before is not null) Console.Error.WriteLine($"- {before}");
    if (after is not null) Console.Error.WriteLine($"+ {after}");
}
return 1;
