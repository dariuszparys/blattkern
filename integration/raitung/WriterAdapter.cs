using Blattkern;

namespace Raitung.Pdf.Internal;

internal sealed record HybridSettings(
    string FileName,
    AttachmentRelationship Relationship,
    DateTimeOffset Timestamp,
    FacturXMetadata FacturX);

internal static class WriterAdapter
{
    private static readonly Lazy<byte[]> s_srgb = new(LoadProfile);

    public static byte[] Write(byte[] carrier, byte[] invoice, HybridSettings settings)
    {
        using var pdf = PdfDocument.Open(carrier);
        using var existing = new MemoryStream();
        var packet = pdf.TryCopyCatalogXmpTo(existing)
            ? XmpPacket.Merge(existing.ToArray(), settings.FacturX)
            : null;

        if (packet is null)
        {
            var info = pdf.ReadInformation();
            packet = XmpPacket.Create(
                new DocumentInfo(info.Title, info.Author, info.Subject, info.Keywords, info.Creator,
                    info.Producer, info.CreationDate, info.ModificationDate),
                settings.Timestamp, settings.FacturX);
        }

        using var payload = new MemoryStream(invoice, writable: false);
        using var result = new MemoryStream();
        var request = new PdfAttachmentRequest(settings.FileName, "text/xml", payload, payload.Length)
        {
            Relationship = settings.Relationship.ToString(),
            ModificationTime = settings.Timestamp,
            Description = $"Invoice XML ({settings.FacturX.ConformanceLevel})",
        };
        pdf.WriteWithAttachment(request, result, new PdfWriteOptions
        {
            Conversion = new PdfA3ConversionOptions(s_srgb.Value),
            ReplacementXmp = packet,
        });
        return result.ToArray();
    }

    private static byte[] LoadProfile()
    {
        using var stream = typeof(WriterAdapter).Assembly.GetManifestResourceStream("Raitung.Pdf/sRGB-v2-micro.icc")
            ?? throw new InvalidOperationException("The bundled sRGB profile is missing.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
