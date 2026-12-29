using System.Globalization;
using Blattkern;

try
{
    if (args is ["create", var output])
    {
        PumpReport.Create("fixtures", output);
        Console.WriteLine("Recovered the files for each page and chart. Validate pump.pdf as PDF/A-3b.");
    }
    else if (args is ["read", var report, var page] && int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        Console.WriteLine(PumpReport.Read(report, number));
    else if (args is ["chart", var charts, var title])
        Console.WriteLine(PumpReport.ReadChart(charts, title));
    else
    {
        Console.Error.WriteLine("Run from the repository root with create <directory>, read <report.pdf> <page> or chart <report.pdf> <title>.");
        return 2;
    }
    return 0;
}
catch (Exception error) when (error is InvalidDataException or PdfException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
