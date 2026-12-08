using Blattkern;
using Raitung.Pdf.Tests.Carriers;

namespace Raitung.Pdf.Tests;

public sealed class StreamContractTests
{
    [Fact]
    public void Read_operations_retain_the_original_zero_position_memory_stream_contract()
    {
        using var input = new MemoryStream(CarrierFactory.AlreadyHybrid());
        Assert.NotNull(HybridPdf.Extract(input));
        Assert.Equal(0, input.Position);
        Assert.NotNull(HybridPdf.CheckConsistency(input));
        Assert.Equal(0, input.Position);
        Assert.True(input.CanRead);
    }

    [Fact]
    public void Oversized_read_fails_before_buffering_or_changing_the_cursor()
    {
        using var input = new OversizedInput();
        var error = Assert.Throws<HybridPdfException>(() => HybridPdf.Extract(input));
        Assert.Equal(PdfErrorCode.LimitExceeded, Assert.IsType<PdfException>(error.InnerException).Code);
        Assert.Equal(0, input.Position);
        Assert.True(input.CanRead);
    }

    private sealed class OversizedInput : MemoryStream
    {
        public override long Length => (512L << 20) + 1;
    }
}
