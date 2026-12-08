using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Raitung.Pdf;
using Raitung.Validation;

var mode = args[0];
if (mode == "generate")
{
    byte[] xml = File.ReadAllBytes(args[2]);
    byte[] pdf = HybridPdf.Create(File.ReadAllBytes(args[1]), xml, new HybridPdfOptions
    {
        Timestamp = new DateTimeOffset(2026, 12, 8, 14, 30, 0, TimeSpan.Zero),
        FileName = "Factur-X.XML",
        Relationship = AttachmentRelationship.Data
    });
    File.WriteAllBytes(args[3], pdf);
    return;
}

if (mode == "verify-fresh")
{
    byte[] pdf = File.ReadAllBytes(args[1]);
    byte[] expected = File.ReadAllBytes(args[2]);
    var invoice = HybridPdf.Extract(pdf);
    if (invoice?.FileName != "Factur-X.XML" || invoice.Relationship != AttachmentRelationship.Data ||
        !invoice.IsAssociatedFile || !invoice.Xml.Span.SequenceEqual(expected))
        throw new InvalidDataException("Fresh hybrid did not preserve the invoice metadata and exact XML bytes.");
    return;
}

var validator = new InvoiceValidator();
var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
foreach (var path in File.ReadLines(args[1]))
{
    var input = File.ReadAllBytes(path);
    var digest = Convert.ToHexStringLower(SHA256.HashData(input));
    foreach (var operation in mode.Split(','))
    {
        object? result;
        try
        {
            result = operation switch
            {
                "extract" => Extract(input),
                "validate" => validator.ValidatePdf(input),
                "check" => HybridPdf.Check(input),
                "consistency" => HybridPdf.CheckConsistency(input),
                _ => throw new ArgumentException(operation)
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new { error = ex.GetType().Name, detail = ex.Message, cause = ex.InnerException?.GetType().Name };
        }
        Console.WriteLine(JsonSerializer.Serialize(new { path, digest, operation, result }, options));
    }
}

static object? Extract(byte[] input)
{
    var invoice = HybridPdf.Extract(input);
    using var stream = new ForwardInput(new MemoryStream([0, ..input]) { Position = 1 });
    var streamed = HybridPdf.Extract(stream);
    if (!stream.CanRead || stream.ReadByte() != -1 || (streamed is null) != (invoice is null) ||
        (invoice != null && (invoice.FileName != streamed!.FileName || invoice.Relationship != streamed.Relationship
        || invoice.IsAssociatedFile != streamed.IsAssociatedFile || !invoice.Xml.Span.SequenceEqual(streamed.Xml.Span))))
        throw new InvalidOperationException("Stream/byte-array extraction contracts disagree.");
    return invoice == null ? null : new { invoice.FileName, invoice.Relationship, invoice.IsAssociatedFile,
        length = invoice.Xml.Length, xmlSha256 = Convert.ToHexStringLower(SHA256.HashData(invoice.Xml.Span)) };
}

sealed class ForwardInput(Stream source) : Stream
{
    public override bool CanRead => source.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, count);
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) source.Dispose(); base.Dispose(disposing); }
}
