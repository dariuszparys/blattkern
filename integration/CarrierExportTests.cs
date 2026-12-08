using Raitung.Pdf.Tests.Carriers;

namespace Raitung.Pdf.Tests;

public sealed class CarrierExportTests
{
    [Fact]
    public void Export_reference_carriers()
    {
        var path = Environment.GetEnvironmentVariable("CARRIER_EXPORT");
        Assert.SkipWhen(path is null, "Comparison fixture export only.");
        Directory.CreateDirectory(path!);
        foreach (var carrier in CarrierFactory.All)
            File.WriteAllBytes(Path.Combine(path!, carrier.Name + ".pdf"), carrier.Create());
    }
}
