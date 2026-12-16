using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blattkern;

if (args is not ["baseline" or "candidate", var expectedHash, var earlier])
    throw new ArgumentException("Run through tests/compatibility.py.");
var loaded = File.ReadAllBytes(typeof(PdfDocument).Assembly.Location);
if (Convert.ToHexStringLower(SHA256.HashData(loaded)) != expectedHash)
    throw new InvalidDataException("Loaded a different Blattkern assembly from the expected package.");

// Only the published writer creates this input. The ICC and XMP stand-ins exercise
// the update operations. Independent conformance checks use real archival metadata.
var conversion = new PdfWriteOptions
{
    Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()),
    ReplacementXmp = "<xmp/>"u8.ToArray()
};
var associated = new PdfWriteOptions { IsPdfA3 = true };
if (args[0] == "baseline")
{
    var builder = new PdfDocumentBuilder();
    var font = builder.RegisterFont(File.ReadAllBytes("fixtures/fonts/Lato-Regular.ttf"));
    builder.AddPage(200, 300).DrawText(font, 12, "Aé", 20, 240);
    builder.AddPage(300, 200).DrawText(font, 10, "€", 30, 120);
    byte[] pages = builder.Finish();
    using var pdf = PdfDocument.Open(pages);
    using var data = new MemoryStream([0, 0xff, 10, 0x80]);
    using var result = new MemoryStream();
    pdf.WriteWithAttachment(Request("café.bin", data, conversion), result, conversion);
    File.WriteAllBytes(earlier, result.ToArray());
}

byte[] original = File.ReadAllBytes(earlier);
// Two aliases and /AF share one Filespec. The other has the same display name
// but different bytes. Header padding permits ordinary reading and appending.
byte[] padded = TestPdfFile.Build([
    "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a) 5 0 R (b) 5 0 R (c) 6 0 R] >> >> /AF [5 0 R] >>",
    "<< /Type /Pages /Count 1 /Kids [3 0 R] /Resources << >> >>",
    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 200] /Rotate 90 /Contents 4 0 R >>",
    TestPdfFile.Stream("BI /W 1 /H 1 /BPC 8 /CS /G ID x EI"),
    "<< /Type /Filespec /F (same.bin) /AFRelationship /Data /EF << /F 7 0 R >> >>",
    "<< /Type /Filespec /F (same.bin) /EF << /F 8 0 R >> >>",
    TestPdfFile.Stream("left"), TestPdfFile.Stream("right")
], "/ID [<abcd><abcd>]", "1.7", headerEnd: " \n");

var observations = new
{
    EarlierWriter = Read(original),
    AssociatedUpdate = Update(original, associated),
    Conversion = Update(original, conversion),
    PaddedHeader = Read(padded),
    OrdinaryUpdate = Update(padded, PdfWriteOptions.Default),
    RefusedAssociation = Update(padded, associated),
    RefusedConversion = Update(padded, conversion),
    Errors = ErrorCodes<PdfErrorCode>(),
    TextErrors = ErrorCodes<PdfTextError>(),
    Malformed = Outcome(() => PdfDocument.Open("invalid"u8.ToArray()).Dispose()),
    Duplicate = Update(original, associated, "café.bin"),
    Limits = Limits(original)
};
Console.WriteLine(JsonSerializer.Serialize(observations, new JsonSerializerOptions
{
    Converters = { new JsonStringEnumConverter() }
}));

static Dictionary<string, int> ErrorCodes<T>() where T : struct, Enum =>
    Enum.GetNames<T>().ToDictionary(name => name, name => Convert.ToInt32(Enum.Parse<T>(name)));

static object Read(byte[] input)
{
    using var pdf = PdfDocument.Open(input);
    var inspection = pdf.InspectPdfA3Carrier();
    var files = pdf.ListAttachments();
    var specs = pdf.ListFileSpecifications();
    if (files.Count != specs.Count || files.Select(f => f.Handle).Distinct().Count() != files.Count)
        throw new InvalidDataException("Inconsistent file identities.");
    using var xmp = new MemoryStream();
    return new
    {
        inspection.HasPdfA3Header, Findings = inspection.Findings.Select(f => f.Kind).ToArray(),
        Xmp = pdf.TryCopyCatalogXmpTo(xmp) ? xmp.ToArray() : null,
        Pages = pdf.ReadPageEvidence().Select(p => new
        {
            p.Number, p.CropBox, p.Rotation, p.ImageCount, p.Error, p.Glyphs
        }).ToArray(),
        Attachments = files.Select((file, i) =>
        {
            var bytes = pdf.ReadAttachment(file.Handle);
            using var copy = new MemoryStream();
            pdf.CopyAttachmentTo(file.Handle, copy);
            if (specs[i].DisplayName != file.DisplayName || specs[i].Sources != file.Sources ||
                specs[i].Relationship != file.Relationship ||
                pdf.ReadEmbeddedFile(specs[i].Handle) is not { } embedded ||
                !bytes.Span.SequenceEqual(embedded.Span) || !bytes.Span.SequenceEqual(copy.ToArray()))
                throw new InvalidDataException($"Extraction APIs disagree on attachment {i}.");
            return new
            {
                file.DisplayName, file.FileName, file.UnicodeFileName, file.Sources, file.NameTreeKeys,
                file.MediaType, file.DeclaredSize, file.Relationship, Bytes = bytes
            };
        }).ToArray()
    };
}

static PdfAttachmentRequest Request(string name, MemoryStream data, PdfWriteOptions options) =>
    new(name, "application/octet-stream", data, data.Length)
    {
        Relationship = options.IsPdfA3 || options.Conversion != null ? "Data" : null,
        ModificationTime = DateTimeOffset.UnixEpoch
    };

static object Update(byte[] input, PdfWriteOptions options, string name = "new.bin")
{
    using var pdf = PdfDocument.Open(input);
    using var data = new MemoryStream([0xab, 0, 0xcd]);
    using var output = new MemoryStream();
    try { pdf.WriteWithAttachment(Request(name, data, options), output, options); }
    catch (PdfException error)
    {
        if (output.Length != 0 || data.Position != 0)
            throw new InvalidDataException("A refused update wrote output or consumed data.", error);
        return new { error.Code };
    }
    byte[] updated = output.ToArray();
    if (updated.Length <= input.Length || !updated.AsSpan().StartsWith(input))
        throw new InvalidDataException("The update did not preserve the exact input prefix.");
    return Read(updated);
}

static object Limits(byte[] input)
{
    var builder = new PdfDocumentBuilder();
    using var pdf = PdfDocument.Open(input);
    const int attachmentLimit = 64 << 20, xmpLimit = 4 << 20;
    using var payload = new MemoryStream(new byte[attachmentLimit + 1]);
    var packet = new byte[xmpLimit + 1];
    Array.Fill(packet, (byte)' ');
    "<xmp/>"u8.CopyTo(packet);
    void Write(int size, int xmpSize = 0)
    {
        payload.Position = 0;
        var options = xmpSize == 0 ? null : new PdfWriteOptions { ReplacementXmp = packet.AsMemory(0, xmpSize) };
        pdf.WriteWithAttachment(new PdfAttachmentRequest("large.bin", "application/octet-stream", payload, size),
            Stream.Null, options);
    }

    return new
    {
        PdfOpenOptions.Default.MaximumParsedValues,
        OneParsedValue = Outcome(() => PdfDocument.Open(input, options: new() { MaximumParsedValues = 1 }).Dispose()),
        Pages256 = Outcome(() => { for (int i = 0; i < 256; i++) builder.AddPage(100, 100); }),
        Page257 = Outcome(() => builder.AddPage(100, 100)),
        Attachment64MiB = Outcome(() => Write(attachmentLimit)),
        AttachmentOver64MiB = Outcome(() => Write(attachmentLimit + 1)),
        Xmp4MiB = Outcome(() => Write(0, xmpLimit)),
        XmpOver4MiB = Outcome(() => Write(0, xmpLimit + 1))
    };
}

static string Outcome(Action operation)
{
    try { operation(); return "Accepted"; }
    catch (PdfException error) { return error.Code.ToString(); }
}
