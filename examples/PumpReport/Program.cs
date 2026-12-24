using System.Globalization;

if (args is ["create", var output])
{
    PumpReport.Create("fixtures", output);
    Console.WriteLine("Recovered the files for each page. Validate pump.pdf as PDF/A-3b.");
}
else if (args is ["read", var report, var page] && int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
    Console.WriteLine(PumpReport.Read(report, number));
else throw new ArgumentException("Run from the repository root with create <directory> or read <report.pdf> <page>.");
