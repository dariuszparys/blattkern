if (args is ["create", var output])
{
    FlowReport.Create("fixtures", output);
    Console.WriteLine("Recovered flow.csv. Validate data.pdf as PDF/A-3b before running append.");
}
else if (args is ["append", var directory])
{
    FlowReport.Append("fixtures", directory);
    Console.WriteLine("Recovered flow.csv and method.txt. Validate report.pdf as PDF/A-3b.");
}
else throw new ArgumentException("Run from the repository root with create or append and an output directory.");
