using System.Globalization;
using Blattkern;

try
{
    if (args is ["create", var output])
    {
        PumpReport.Create("fixtures", output);
        Console.WriteLine("Recovered the files for each page. Validate pump.pdf as PDF/A-3b.");
    }
    else if (args is ["read", var report, var page] && int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        Console.WriteLine(PumpReport.Read(report, number));
    else
    {
        Console.Error.WriteLine("Run from the repository root with create <directory> or read <report.pdf> <page>.");
        return 2;
    }
    return 0;
}
catch (Exception error) when (error is InvalidDataException or PdfException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
