using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

[SupportedOSPlatform("browser")]
internal static partial class Program
{
    private static void Main() { }

    // Files live in memory here, so the fixtures are resources and the finished PDF goes back to JavaScript.
    [JSExport]
    internal static byte[] CreateReport()
    {
        var assembly = typeof(Program).Assembly;
        foreach (string name in assembly.GetManifestResourceNames())
        {
            string path = Path.Combine("fixtures", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var resource = assembly.GetManifestResourceStream(name)!;
            using var file = File.Create(path);
            resource.CopyTo(file);
        }
        FlowReport.CreateComplete("fixtures", "report");
        return File.ReadAllBytes(Path.Combine("report", "complete.pdf"));
    }
}
