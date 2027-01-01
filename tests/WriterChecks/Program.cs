using System.Globalization;
using System.Text;
using Blattkern;

if (args is ["--write-page-fixture", var outputPath])
{
    File.WriteAllBytes(outputPath, PageWriterChecks.CreateFixture());
    return;
}
if (args is ["--write-text-fixture", var fixturesDirectory, var textOutputPath])
{
    File.WriteAllBytes(textOutputPath, TextDrawingFixture.Create(fixturesDirectory));
    return;
}
if (args is ["--write-page-links", var linkFixtures, var linkDirectory])
{
    PageLinkChecks.WriteFixtures(linkFixtures, linkDirectory);
    return;
}
if (args.Length != 1) throw new ArgumentException(
    "Supply the fixtures directory, --write-page-fixture <output.pdf>, --write-text-fixture <fixtures> <output.pdf>, or --write-page-links <fixtures> <directory>.");
byte[] carrier = File.ReadAllBytes(Path.Combine(args[0], "no-attachment.pdf"));
PageWriterChecks.Run();
StreamCompressionChecks.Run();
Md5ChecksumChecks.Run();
FontMeasurementChecks.Run(args[0]);
CheckStreamsAndUnicode(carrier);
CheckVersions(carrier);
CheckPdfA3Limits(carrier);
CheckArchivalConversion(carrier);
CheckNewReport(args[0], carrier);
CheckSharedArchivalContainers();
CheckLegacySharedTree();
CheckLinearized(File.ReadAllBytes(Path.Combine(args[0], "reader", "forward-prev.pdf")), 1);
CheckLinearized(LinearizedCarrier(), 0);
CheckMetadata(carrier);
MetadataChecks.Run();
CheckFilePublication(carrier);
BatchAttachmentChecks.Run(args[0]);
PageLinkChecks.Run(args[0]);
CheckSizeLimits(carrier);
CheckWholeOutputLimit(carrier);
Console.WriteLine("Verified fresh PDF pages, lines and searchable text, TrueType registration and text metrics, writer API streams, Unicode, versions, metadata, attachment checksums, linearized carriers, atomic publishing, attachment sets, page links and size limits.");

static void CheckStreamsAndUnicode(byte[] carrier)
{
    using var input = new MemoryStream(carrier);
    using var pdf = PdfDocument.Open(input, leaveOpen: true);
    using var underlying = new MemoryStream("skipVALUEtail"u8.ToArray()) { Position = 4 };
    using var content = new ShortReadStream(underlying);
    var request = new PdfAttachmentRequest("Ü😀.xml", "text/xml", content, 5);
    using var bytes = new MemoryStream();
    using var destination = new NonSeekableOutput(bytes);
    pdf.WriteWithAttachment(request, destination);
    Check(underlying.Position == 9 && content.CanRead && destination.CanWrite, "Short reads, length and ownership");
    byte[] first = bytes.ToArray();

    underlying.Position = 4;
    using var repeat = new MemoryStream();
    pdf.WriteWithAttachment(request, repeat);
    Check(first.AsSpan().SequenceEqual(repeat.ToArray()), "Deterministic output");
    Check(first.AsSpan(0, carrier.Length).SequenceEqual(carrier), "Unmodified source prefix");
    using var reopened = PdfDocument.Open(first);
    var attachment = reopened.ListAttachments().Single();
    Check(attachment.FileName == "__.xml" && attachment.UnicodeFileName == request.FileName &&
        attachment.DisplayName == request.FileName, "Unicode scalar fallback and display name");
    var key = attachment.NameTreeKeys.Single();
    byte[] expectedKey = [0xfe, 0xff, .. Encoding.BigEndianUnicode.GetBytes(request.FileName)];
    Check(key.Bytes.Span.SequenceEqual(expectedKey) && key.Text == request.FileName, "UTF-16BE name-tree key");
    using var result = new MemoryStream();
    reopened.CopyAttachmentTo(attachment.Handle, result);
    Check(result.ToArray().AsSpan().SequenceEqual("VALUE"u8), "Exact bytes from current content position");

    using var rejected = new MemoryStream();
    ExpectPdf(PdfErrorCode.DuplicateAttachment, () => reopened.WriteWithAttachment(request, rejected));
    Check(rejected.Length == 0 && underlying.Position == 9, "Duplicate key fails before consuming content");
    Expect<ArgumentException>(() => pdf.WriteWithAttachment(Request("alias"), input));
    Expect<ArgumentException>(() => pdf.WriteWithAttachment(new PdfAttachmentRequest("alias", "text/plain", input, 0), rejected));
    Expect<ArgumentException>(() => pdf.WriteWithAttachment(new PdfAttachmentRequest("alias", "text/plain", rejected, 0), rejected));
    using var shared = new MemoryStream(carrier, 0, carrier.Length, true, true);
    using var borrowed = PdfDocument.Open((ReadOnlyMemory<byte>)carrier);
    Expect<ArgumentException>(() => borrowed.WriteWithAttachment(new PdfAttachmentRequest("alias", "text/plain", shared, 1), rejected));
    using var occupied = new MemoryStream();
    occupied.WriteByte(0);
    Expect<ArgumentException>(() => pdf.WriteWithAttachment(Request("test"), occupied));
    pdf.Dispose();
    Check(input.CanRead, "leaveOpen retains the source");
    Expect<ObjectDisposedException>(() => pdf.WriteWithAttachment(request, rejected));
    using var owned = new MemoryStream(carrier);
    PdfDocument.Open(owned).Dispose();
    Check(!owned.CanRead, "Document closes an owned source");
}

static void CheckVersions(byte[] carrier)
{
    foreach (byte minor in "456"u8)
    {
        byte[] old = (byte[])carrier.Clone();
        old[7] = minor;
        using var pdf = PdfDocument.Open(old);
        using var updated = PdfDocument.Open(Write(pdf, Request("plain.xml")));
        var plain = updated.ListAttachments().Single();
        Check(plain.FileName == "plain.xml" && plain.UnicodeFileName == null &&
            plain.NameTreeKeys.Single().Bytes.Span.SequenceEqual("plain.xml"u8), "Legacy plain filename");
        ExpectPdf(PdfErrorCode.UnsupportedFeature, () => Write(pdf, Request("λ.xml")));
        ExpectPdf(PdfErrorCode.UnsupportedFeature, () => Write(pdf, Request("plain.xml") with { Relationship = "Data" }));
    }
    using var ordinary = PdfDocument.Open(carrier);
    ExpectPdf(PdfErrorCode.UnsupportedFeature, () => Write(ordinary, Request("plain.xml") with { Relationship = "Data" }));
    using var invalidTree = PdfDocument.Open(WithCatalog(carrier,
        "/Names << /EmbeddedFiles << /Names [(a) 3 0 R] /Limits [(a)(a)] >> >>"));
    ExpectPdf(PdfErrorCode.MalformedPdf, () => Write(invalidTree, Request("new")));
    var raised = WithCatalog(carrier, "/Version /2.0");
    raised[7] = (byte)'4';
    using var modern = PdfDocument.Open(raised);
    using var associated = PdfDocument.Open(Write(modern, Request("λ.xml") with { Relationship = "Data" }));
    var attachment = associated.ListAttachments().Single();
    Check(attachment.Relationship == "Data" && attachment.Sources ==
        (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf), "Catalog version overrides header");
}

static void CheckPdfA3Limits(byte[] carrier)
{
    using var pdf = PdfDocument.Open(WithCatalog(carrier, "", trailerEntries: "/ID [<abcd><abcd>]"));
    var options = new PdfWriteOptions { IsPdfA3 = true };
    var request = new PdfAttachmentRequest(new string('a', 16_382), "text/" + new string('b', 122), Stream.Null, 0)
    {
        Relationship = new string('c', 127),
        ModificationTime = DateTimeOffset.UnixEpoch,
    };
    using var output = PdfDocument.Open(Write(pdf, request, options));
    var attachment = output.ListAttachments().Single();
    Check(attachment.UnicodeFileName == request.FileName && attachment.MediaType == request.MediaType &&
        attachment.Relationship == request.Relationship, "PDF/A-3 name and string limits");
    ExpectPdf(PdfErrorCode.LimitExceeded, () => Write(pdf, request with { FileName = request.FileName + "a" }, options));
    ExpectPdf(PdfErrorCode.LimitExceeded, () => Write(pdf, request with { MediaType = request.MediaType + "b" }, options));
    ExpectPdf(PdfErrorCode.LimitExceeded, () => Write(pdf, request with { Relationship = request.Relationship + "c" }, options));
}

static void CheckMetadata(byte[] carrier)
{
    using var original = PdfDocument.Open(carrier);
    using var packet = new MemoryStream();
    Check(!original.TryCopyCatalogXmpTo(packet), "Absent XMP");
    byte[] old = "<old-packet/>"u8.ToArray();
    byte[] replacement = "<replacement/>"u8.ToArray();
    var options = new PdfWriteOptions { ReplacementXmp = replacement };
    using var source = PdfDocument.Open(WithCatalog(carrier, "/Metadata 4 0 R", old));
    using var preserved = PdfDocument.Open(Write(source, Request("plain"), null));
    Check(preserved.TryCopyCatalogXmpTo(packet) && packet.ToArray().AsSpan().SequenceEqual(old), "Existing XMP preserved");
    using var changed = PdfDocument.Open(Write(source, Request("plain"), options));
    packet.SetLength(0);
    Check(changed.TryCopyCatalogXmpTo(packet) && packet.ToArray().AsSpan().SequenceEqual(replacement), "Replacement XMP");

    using var unsupported = PdfDocument.Open(WithCatalog(carrier, "/Metadata 4 0 R", "1234>"u8.ToArray(), "/Filter /ASCIIHexDecode"));
    ExpectPdf(PdfErrorCode.UnsupportedFeature, () => unsupported.TryCopyCatalogXmpTo(packet));
    using var stillUnsupported = PdfDocument.Open(Write(unsupported, Request("plain")));
    ExpectPdf(PdfErrorCode.UnsupportedFeature, () => stillUnsupported.TryCopyCatalogXmpTo(packet));
    using var replaced = PdfDocument.Open(Write(unsupported, Request("plain"), options));
    packet.SetLength(0);
    Check(replaced.TryCopyCatalogXmpTo(packet) && packet.ToArray().AsSpan().SequenceEqual(replacement), "Replace without decoding old XMP");
}

static void CheckArchivalConversion(byte[] carrier)
{
    var earlier = (byte[])carrier.Clone();
    earlier[7] = (byte)'3';
    const string info = "/Info << /Title <FEFF004100DF> /Author <4A6F738E> /CreationDate (D:20261203123000-05'30') >>";
    using var original = PdfDocument.Open(WithCatalog(earlier, "/Version /1.3", trailerEntries: info));
    var details = original.ReadInformation();
    Check(details.Title == "Aß" && details.Author == "Jos”" &&
        details.CreationDate == new DateTimeOffset(2026, 12, 3, 12, 30, 0, TimeSpan.FromMinutes(-330)), "Document info encodings and offset");
    ExpectPdf(PdfErrorCode.UnsupportedFeature, () => Write(original, Request("ordinary")));
    var options = new PdfWriteOptions
    {
        Conversion = new PdfA3ConversionOptions("profile-sentinel"u8.ToArray()),
        ReplacementXmp = "<archival/>"u8.ToArray()
    };
    using var xml = new MemoryStream("abc"u8.ToArray());
    var request = new PdfAttachmentRequest("test.xml", "text/xml", xml, xml.Length)
    {
        Relationship = "Data", Description = "A description", ModificationTime = details.CreationDate
    };
    var requireExistingProfile = options with { Conversion = new PdfA3ConversionOptions() };
    using var empty = new MemoryStream();
    Expect<ArgumentException>(() => original.WriteWithAttachment(request, empty, requireExistingProfile));
    Check(xml.Position == 0 && empty.Length == 0, "Missing ICC detected before reading attachment or writing output");
    var output = Write(original, request, options);
    string serialized = Encoding.Latin1.GetString(output);
    Check(serialized.Contains("/Version /1.7", StringComparison.Ordinal) &&
        serialized.Contains("/CheckSum <900150983CD24FB0D6963F7D28E17F72>", StringComparison.Ordinal) &&
        serialized.Contains("/GTS_PDFA1", StringComparison.Ordinal) &&
        serialized.Contains("profile-sentinel", StringComparison.Ordinal), "Archival version, ICC and embedded checksum");
    using var reopened = PdfDocument.Open(output);
    var invoice = reopened.ListAttachments().Single();
    Check(invoice.Sources == (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf) &&
        invoice.Relationship == "Data" && reopened.ReadAttachment(invoice.Handle).Span.SequenceEqual("abc"u8), "Archival registration and bytes");
    var preserved = Write(reopened, Request("second") with { Relationship = "Unspecified", ModificationTime = DateTimeOffset.UnixEpoch },
        requireExistingProfile);
    Check(preserved.AsSpan(0, output.Length).SequenceEqual(output) && preserved.AsSpan(output.Length).IndexOf("profile-sentinel"u8) < 0,
        "Existing output intent is reused without a fallback");
}

static void CheckNewReport(string fixtures, byte[] carrier)
{
    byte[] pages = TextDrawingFixture.Create(fixtures);
    using var original = PdfDocument.Open(pages);
    using var output = new MemoryStream();
    var metadata = new PdfA3Metadata { Title = "Flow & pressure", Author = "Test lab", CreationTime = DateTimeOffset.UnixEpoch };
    var conversion = new PdfA3ConversionOptions("profile"u8.ToArray()) { Metadata = metadata };
    var options = new PdfWriteOptions { Conversion = conversion };
    var csv = Text("readings.csv", "flow\n42\n") with
    {
        MediaType = "text/csv", Relationship = "Data", ModificationTime = DateTimeOffset.UnixEpoch
    };
    Expect<ArgumentException>(() => original.WriteWithAttachment(csv, output, options with { IsPdfA3 = true }));
    Expect<ArgumentException>(() => original.WriteWithAttachment(csv, output, options with { ReplacementXmp = "<custom/>"u8.ToArray() }));
    Expect<ArgumentException>(() => original.WriteWithAttachment(csv, output, options with { Conversion = conversion with { Metadata = null } }));
    Expect<ArgumentException>(() => original.WriteWithAttachment(csv, output, options with { Conversion = new PdfA3ConversionOptions { Metadata = metadata } }));
    Expect<ArgumentException>(() => original.WriteWithAttachment(csv with { Relationship = null }, output, options));
    Expect<ArgumentException>(() => original.WriteWithAttachment(csv with { ModificationTime = null }, output, options));
    ExpectPdf(PdfErrorCode.LimitExceeded, () => original.WriteWithAttachment(csv with { ContentLength = (64 << 20) + 1 }, output, options));
    ExpectPdf(PdfErrorCode.LimitExceeded, () => original.WriteWithAttachment(csv, output, options with
    {
        Conversion = conversion with { Metadata = metadata with { Title = new string('&', 1 << 20) } }
    }));
    using var existingInfo = PdfDocument.Open(WithCatalog(carrier, "", trailerEntries: "/Info << /Author (lab) >>"));
    using var actions = PdfDocument.Open(WithCatalog(carrier, "/AA << >>"));
    using var signed = PdfDocument.Open(WithCatalog(carrier, "/Perms << /DocMDP 2 0 R >>"));
    ExpectPdf(PdfErrorCode.UnsupportedFeature, () => existingInfo.WriteWithAttachment(csv, output, options));
    ExpectPdf(PdfErrorCode.UnsupportedFeature, () => actions.WriteWithAttachment(csv, output, options));
    ExpectPdf(PdfErrorCode.ProtectedDocument, () => signed.WriteWithAttachment(csv, output, options));
    using var duplicate = PdfDocument.Open(Write(original, Request(csv.FileName)));
    ExpectPdf(PdfErrorCode.DuplicateAttachment, () => duplicate.WriteWithAttachment(csv, output, options));

    // Inspection and conversion fit separately. Generating metadata combines them in one operation.
    var blank = new PdfDocumentBuilder();
    blank.AddPage(100, 100);
    using var limited = PdfDocument.Open(blank.Finish(), options: new PdfOpenOptions { MaximumParsedValues = 80 });
    ExpectPdf(PdfErrorCode.LimitExceeded, () => limited.WriteWithAttachment(csv, output, options));
    Check(output.Length == 0 && csv.Content.Position == 0, "Failed report consumed an input or wrote output.");
    Check(limited.InspectPdfA3Carrier().Findings.Count == 0, "Blank report failed standalone inspection.");
    Write(limited, csv, options with
    {
        Conversion = conversion with { Metadata = null }, ReplacementXmp = metadata.CreateXmp()
    });
    csv.Content.Position = 0;

    string directory = Directory.CreateTempSubdirectory("blattkern-report-").FullName;
    try
    {
        string path = Path.Combine(directory, "report.pdf");
        Expect<EndOfStreamException>(() => original.WriteWithAttachment(csv with { Content = Stream.Null }, path, options));
        Check(!Directory.EnumerateFileSystemEntries(directory).Any(), "Partial report published.");
        original.WriteWithAttachment(csv, path, options);
        var first = File.ReadAllBytes(path);
        Check(first.AsSpan().StartsWith(pages), "Ordinary pages changed.");
        using var report = PdfDocument.Open(first);
        CheckReport(report, 1);
        var method = Text("procedure.txt", "Average") with { Relationship = "Supplement", ModificationTime = DateTimeOffset.UnixEpoch };
        ExpectPdf(PdfErrorCode.UnsupportedFeature, () => report.WriteWithAttachment(method, output, options));
        Check(method.Content.Position == 0 && output.Length == 0, "Existing XMP implicitly replaced.");
        var final = Write(report, method, new PdfWriteOptions { IsPdfA3 = true });
        Check(final.AsSpan().StartsWith(first), "First archival revision changed.");
        using var reopened = PdfDocument.Open(final);
        CheckReport(reopened, 2);
        var second = reopened.ListAttachments().Single(a => a.DisplayName == method.FileName);
        Check(second.Relationship == "Supplement" && reopened.ReadAttachment(second.Handle).Span.SequenceEqual("Average"u8),
            "Supplement recovery failed.");
    }
    finally { Directory.Delete(directory, recursive: true); }

    void CheckReport(PdfDocument pdf, int count)
    {
        using var packet = new MemoryStream();
        Check(pdf.TryCopyCatalogXmpTo(packet) && packet.ToArray().AsSpan().SequenceEqual(metadata.CreateXmp()), "Generated XMP changed.");
        var data = pdf.ListAttachments().Single(a => a.DisplayName == csv.FileName);
        Check(pdf.ListAttachments().Count == count && data.Relationship == "Data" && data.MediaType == csv.MediaType &&
            data.Sources == (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf) &&
            pdf.ReadAttachment(data.Handle).Span.SequenceEqual("flow\n42\n"u8), "Report data recovery failed.");
    }
}

static void CheckSharedArchivalContainers()
{
    // Optimizers can deduplicate equal objects even when their owners use them for different purposes.
    // The empty annotation list is also the catalog's association and output-intent arrays; the page
    // and the catalog share metadata, and the empty destination tree is also the embedded-files tree.
    byte[] carrier = TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R /AF 4 0 R /OutputIntents 4 0 R /Metadata 5 0 R /Names 6 0 R >>",
        "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> /Annots 4 0 R /Metadata 5 0 R >>",
        "[]",
        "<< /Type /Metadata /Subtype /XML /Length 6 >>\nstream\n<old/>\nendstream",
        "<< /Dests 7 0 R /EmbeddedFiles 7 0 R >>",
        "<< /Names [] >>",
    ]);
    using var original = PdfDocument.Open(carrier);
    var request = Text("invoice.xml", "<invoice/>") with
    {
        Relationship = "Alternative", ModificationTime = DateTimeOffset.UnixEpoch
    };
    var options = new PdfWriteOptions
    {
        Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()), ReplacementXmp = "<new/>"u8.ToArray()
    };
    byte[] output = Write(original, request, options);
    var update = Encoding.Latin1.GetString(output.AsSpan(carrier.Length));
    foreach (int number in new[] { 4, 5, 6, 7 })
        Check(!update.Contains($"\n{number} 0 obj\n", StringComparison.Ordinal), $"Shared original object {number} was revised");

    using var reopened = PdfDocument.Open(output);
    Check(reopened.InspectPdfA3Carrier().Findings.Count == 0, "Adding the invoice leaves the page annotations empty");
    var file = reopened.ListAttachments().Single();
    Check(file.Sources == (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf) &&
        reopened.ReadAttachment(file.Handle).Span.SequenceEqual("<invoice/>"u8), "Catalog points to the new invoice");
    using var xmp = new MemoryStream();
    Check(reopened.TryCopyCatalogXmpTo(xmp) && xmp.ToArray().AsSpan().SequenceEqual("<new/>"u8), "Catalog points to the new XMP");
}

static void CheckLegacySharedTree()
{
    const string file = "<< /Type /Filespec /F (old.xml) /UF (old.xml) /EF << /F 5 0 R >> >>";
    // The catalog's private alias retains the old names dictionary. Its inline child node holds
    // an inline Filespec, a layout historically accepted by archival conversion.
    byte[] carrier = TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R /Names 4 0 R /BK_OriginalNames 4 0 R >>",
        "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",
        $"<< /EmbeddedFiles << /Kids [<< /Names [(old.xml) {file}] >>] >> >>",
        "<< /Type /EmbeddedFile /Length 3 >>\nstream\nold\nendstream",
    ]);
    using var original = PdfDocument.Open(carrier);
    byte[] output = Write(original, Text("new.xml", "new") with
    {
        Relationship = "Data", ModificationTime = DateTimeOffset.UnixEpoch
    }, new PdfWriteOptions
    {
        Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()), ReplacementXmp = "<new/>"u8.ToArray()
    });
    using var reopened = PdfDocument.Open(output);
    var files = reopened.ListAttachments();
    var old = files.Single(f => f.DisplayName == "old.xml");
    Check(files.Count == 2 && old.Relationship == "Unspecified" &&
        old.Sources == (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf) &&
        reopened.ReadAttachment(old.Handle).Span.SequenceEqual("old"u8), "Existing Filespec is normalized and registered");

    // The old names object still contains just its original key. It now points at the same
    // normalized Filespec as the active catalog, and the original embedded payload stays intact.
    string update = Encoding.Latin1.GetString(output.AsSpan(carrier.Length));
    const string objectHeader = "\n4 0 obj\n";
    int start = update.IndexOf(objectHeader, StringComparison.Ordinal);
    Check(start >= 0, "Original names object was normalized");
    int end = update.IndexOf("\nendobj", start, StringComparison.Ordinal);
    string retained = update[(start + objectHeader.Length)..end];
    string key = $"<{Convert.ToHexString("old.xml"u8)}>";
    var reference = System.Text.RegularExpressions.Regex.Match(retained,
        $$"""^<< /EmbeddedFiles << /Kids \[<< /Names \[{{key}} (\d+ 0 R)\] >>\] >> >>$""");
    Check(reference.Success && update.IndexOf($"{key} {reference.Groups[1].Value}", end, StringComparison.Ordinal) >= 0,
        "The original tree and active catalog share the normalized file without adding new keys to the original");
}

// A linearized carrier gets an ordinary incremental update. Its first-page section is the previous section.
static void CheckLinearized(byte[] carrier, int existing)
{
    using var pdf = PdfDocument.Open(carrier);
    byte[] first = Write(pdf, Text("extra.txt", "first"));
    Check(first.AsSpan(0, carrier.Length).SequenceEqual(carrier), "Linearized carrier is the exact prefix");
    Check(first.AsSpan().SequenceEqual(Write(pdf, Text("extra.txt", "first"))), "Deterministic linearized update");
    Check(TrailerInteger(first, "Prev") == StartXref(carrier), "Update chains to the first-page section");
    // Opening checks that /Size is one past the highest object number of every section.
    using var reopened = PdfDocument.Open(first);
    var files = reopened.ListAttachments();
    Check(files.Count == existing + 1 &&
        reopened.ReadAttachment(files.Single(file => file.DisplayName == "extra.txt").Handle).Span.SequenceEqual("first"u8),
        "Linearized update reopens with the new attachment");
    byte[] second = Write(reopened, Text("more.txt", "second"));
    Check(second.AsSpan(0, first.Length).SequenceEqual(first) && TrailerInteger(second, "Prev") == StartXref(first),
        "Second update chains to the first update");
    using (var twice = PdfDocument.Open(second)) Check(twice.ListAttachments().Count == existing + 2, "Second update attachments");

    var options = new PdfWriteOptions
    {
        Conversion = new PdfA3ConversionOptions("profile-sentinel"u8.ToArray()),
        ReplacementXmp = "<archival/>"u8.ToArray()
    };
    var request = Text("invoice.xml", "<invoice/>") with { Relationship = "Alternative", ModificationTime = DateTimeOffset.UnixEpoch };
    byte[] archival = Write(pdf, request, options);
    Check(archival.AsSpan(0, carrier.Length).SequenceEqual(carrier) && TrailerInteger(archival, "Prev") == StartXref(carrier),
        "Archival update keeps the linearized prefix");
    using var converted = PdfDocument.Open(archival);
    var invoice = converted.ListAttachments().Single(file => file.DisplayName == "invoice.xml");
    Check(invoice.Sources == (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf) &&
        converted.ReadAttachment(invoice.Handle).Span.SequenceEqual("<invoice/>"u8), "Archival registration on a linearized carrier");
}

static PdfAttachmentRequest Text(string name, string content)
{
    var bytes = Encoding.ASCII.GetBytes(content);
    return new PdfAttachmentRequest(name, "text/plain", new MemoryStream(bytes), bytes.Length);
}

static long StartXref(byte[] pdf)
{
    string text = Encoding.Latin1.GetString(pdf);
    return long.Parse(text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0],
        CultureInfo.InvariantCulture);
}

static long TrailerInteger(byte[] pdf, string key)
{
    string text = Encoding.Latin1.GetString(pdf);
    int start = text.IndexOf($"/{key} ", text.LastIndexOf("trailer", StringComparison.Ordinal), StringComparison.Ordinal) + key.Length + 2;
    return long.Parse(text[start..].Split(' ', '>')[0], CultureInfo.InvariantCulture);
}

// A minimal Annex F layout without attachments: the linearization dictionary and the first-page section come first.
// The catalog lives in the main section, whose trailer has no /Root, and the final startxref points to the first page.
static byte[] LinearizedCarrier()
{
    string[] main = [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",
    ];
    // Fixed-width numbers keep every offset stable between the draft and the final layout.
    string Layout(long length, long mainXref)
    {
        var text = new StringBuilder("%PDF-1.7\n%\u00bf\u00f7\u00a2\u00fe\n");
        long dictionary = text.Length;
        text.Append(CultureInfo.InvariantCulture,
            $"4 0 obj\n<< /Linearized 1 /L {length:D10} /H [0 0] /O 3 /E 0 /N 1 /T {mainXref:D10} >>\nendobj\n");
        long firstXref = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n4 1\n{dictionary:D10} 00000 n \ntrailer\n");
        text.Append(CultureInfo.InvariantCulture,
            $"<< /Size 5 /Root 1 0 R /Prev {mainXref:D10} /ID [<0123456789abcdef> <0123456789abcdef>] >>\nstartxref\n0\n%%EOF\n");
        var offsets = new List<long>();
        for (int i = 0; i < main.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{main[i]}\nendobj\n");
        }
        text.Append("xref\n0 4\n0000000000 65535 f \n");
        foreach (long offset in offsets) text.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 4 >>\nstartxref\n{firstXref}\n%%EOF\n");
        return text.ToString();
    }
    string draft = Layout(0, 0);
    return Encoding.Latin1.GetBytes(Layout(draft.Length, draft.LastIndexOf("xref\n0 4\n", StringComparison.Ordinal)));
}

static void CheckFilePublication(byte[] carrier)
{
    string directory = Directory.CreateTempSubdirectory("blattkern-writer-").FullName;
    string target = Path.Combine(directory, "result.pdf");
    try
    {
        using var source = PdfDocument.Open(carrier);
        var shortContent = new PdfAttachmentRequest("short", "text/plain", new MemoryStream("a"u8.ToArray()), 2);
        Expect<EndOfStreamException>(() => source.WriteWithAttachment(shortContent, target));
        Check(shortContent.Content.CanRead && !Directory.EnumerateFileSystemEntries(directory).Any(), "Premature EOF cleanup");

        using var stopReading = new CancellationTokenSource();
        using var interrupted = new ShortReadStream(new MemoryStream("content"u8.ToArray()), stopReading.Cancel);
        var request = new PdfAttachmentRequest("cancel", "text/plain", interrupted, 7);
        Expect<OperationCanceledException>(() => source.WriteWithAttachment(request, target, cancellationToken: stopReading.Token));
        Check(interrupted.CanRead && !Directory.EnumerateFileSystemEntries(directory).Any(), "Cancellation cleanup");

        using var stopWriting = new CancellationTokenSource();
        using var bytes = new MemoryStream();
        using var sink = new NonSeekableOutput(bytes, stopWriting.Cancel);
        Expect<OperationCanceledException>(() => source.WriteWithAttachment(Request("cancel"), sink, cancellationToken: stopWriting.Token));
        Check(sink.CanWrite && bytes.Length > 0, "Cancellation during output copying");

        using var competing = new ShortReadStream(new MemoryStream("x"u8.ToArray()), () => File.WriteAllBytes(target, "winner"u8.ToArray()));
        var race = new PdfAttachmentRequest("race", "text/plain", competing, 1);
        Expect<IOException>(() => source.WriteWithAttachment(race, target));
        Check(File.ReadAllBytes(target).AsSpan().SequenceEqual("winner"u8) &&
            Directory.GetFiles(directory).SequenceEqual([target]), "Competing publisher kept its result");
        File.Delete(target);
        source.WriteWithAttachment(Request("ok"), target);
        using var published = PdfDocument.Open(target);
        Check(published.ListAttachments().Single().DisplayName == "ok", "Successful file publication");
    }
    finally { Directory.Delete(directory, recursive: true); }
}

static void CheckSizeLimits(byte[] carrier)
{
    const int attachmentLimit = 64 << 20;
    const int xmpLimit = 4 << 20;
    string directory = Directory.CreateTempSubdirectory("blattkern-limits-").FullName;
    try
    {
        using var pdf = PdfDocument.Open(carrier);
        using var empty = new MemoryStream();
        var tooMuch = new PdfAttachmentRequest("large", "application/octet-stream", empty, attachmentLimit + 1L);
        ExpectPdf(PdfErrorCode.LimitExceeded, () => pdf.WriteWithAttachment(tooMuch, Stream.Null));
        ExpectPdf(PdfErrorCode.LimitExceeded, () => pdf.WriteWithAttachment(Request("large"), empty,
            new PdfWriteOptions { ReplacementXmp = new byte[xmpLimit + 1] }));
        using var content = File.Create(Path.Combine(directory, "zeros"));
        content.SetLength(attachmentLimit); // A sparse source keeps the exercise's managed memory bounded.
        byte[] xmp = new byte[xmpLimit];
        System.Array.Fill(xmp, (byte)' ');
        "<packet/>"u8.CopyTo(xmp);
        var request = new PdfAttachmentRequest("zeros", "application/octet-stream", content, attachmentLimit);
        string path = Path.Combine(directory, "at-limit.pdf");
        pdf.WriteWithAttachment(request, path, new PdfWriteOptions { ReplacementXmp = xmp });
        using var updated = PdfDocument.Open(path);
        var entry = updated.ListAttachments().Single();
        using var verify = new ZeroCheckingStream();
        updated.CopyAttachmentTo(entry.Handle, verify);
        Check(verify.Written == attachmentLimit && entry.DeclaredSize == attachmentLimit, "Exact attachment limit");
        using var packet = new MemoryStream(xmpLimit);
        Check(updated.TryCopyCatalogXmpTo(packet) && packet.ToArray().AsSpan().SequenceEqual(xmp), "Exact XMP limit");
    }
    finally { Directory.Delete(directory, recursive: true); }
}

static PdfAttachmentRequest Request(string name) => new(name, "text/plain", Stream.Null, 0);

static void CheckWholeOutputLimit(byte[] carrier)
{
    const long maxBytes = 512L << 20;
    string directory = Directory.CreateTempSubdirectory("blattkern-output-limit-").FullName;
    try
    {
        int xref = carrier.AsSpan().IndexOf("xref\n"u8);
        int startOfOffset = carrier.AsSpan().LastIndexOf("startxref\n"u8) + "startxref\n"u8.Length;
        int endOfOffset = startOfOffset + carrier.AsSpan(startOfOffset).IndexOf((byte)'\n');
        long baseline = maxBytes - 4096;
        long overhead = TryAppend(baseline, shouldFit: true) - baseline;
        Check(TryAppend(maxBytes - overhead, shouldFit: true) == maxBytes, "Exact whole-PDF limit");
        Check(TryAppend(maxBytes - overhead + 1, shouldFit: false) == 0, "Over-limit revision rejected before output");

        long TryAppend(long sourceLength, bool shouldFit)
        {
            // xref and startxref move together. The original objects retain their offsets.
            // All three offsets here have nine digits, keeping the footer's length fixed.
            long gap = sourceLength - (carrier.Length + 9 - (endOfOffset - startOfOffset));
            using var source = File.Create(Path.Combine(directory, "sparse.pdf"));
            source.Write(carrier.AsSpan(0, xref));
            source.Position += gap;
            source.Write(carrier.AsSpan(xref, startOfOffset - xref));
            source.Write(Encoding.ASCII.GetBytes((xref + gap).ToString(CultureInfo.InvariantCulture)));
            source.Write(carrier.AsSpan(endOfOffset));
            Check(source.Length == sourceLength, "Exact sparse carrier length");
            using var pdf = PdfDocument.Open(source, leaveOpen: true);
            using var sink = new CountingOutput();
            using var content = new MemoryStream([65]);
            var request = new PdfAttachmentRequest("boundary", "text/plain", content, 1);
            if (shouldFit) pdf.WriteWithAttachment(request, sink);
            else ExpectPdf(PdfErrorCode.LimitExceeded, () => pdf.WriteWithAttachment(request, sink));
            Check(content.Position == (shouldFit ? 1 : 0), "Check the complete revision size before reading content");
            return sink.Written;
        }
    }
    finally { Directory.Delete(directory, recursive: true); }
}

static byte[] Write(PdfDocument pdf, PdfAttachmentRequest request, PdfWriteOptions? options = null)
{
    using var output = new MemoryStream();
    pdf.WriteWithAttachment(request, output, options);
    return output.ToArray();
}

// Append a small, independent classic revision to the generated three-object carrier.
// The revision can upgrade its catalog version or identify the requested metadata stream.
static byte[] WithCatalog(byte[] carrier, string extra, byte[]? metadata = null, string filter = "", string trailerEntries = "")
{
    string original = Encoding.Latin1.GetString(carrier);
    int prev = int.Parse(original[(original.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0],
        CultureInfo.InvariantCulture);
    using var output = new MemoryStream();
    output.Write(carrier);
    void Ascii(string text) => output.Write(Encoding.ASCII.GetBytes(text));
    long catalog = output.Position;
    Ascii($"1 0 obj\n<< /Type /Catalog /Pages 2 0 R {extra} >>\nendobj\n");
    long stream = output.Position;
    if (metadata != null)
    {
        Ascii($"4 0 obj\n<< /Type /Metadata /Subtype /XML /Length {metadata.Length} {filter} >>\nstream\n");
        output.Write(metadata);
        Ascii("\nendstream\nendobj\n");
    }
    long xref = output.Position;
    Ascii($"xref\n1 1\n{catalog:D10} 00000 n \n");
    if (metadata != null) Ascii($"4 1\n{stream:D10} 00000 n \n");
    Ascii($"trailer\n<< /Size {(metadata == null ? 4 : 5)} /Root 1 0 R /Prev {prev} {trailerEntries} >>\nstartxref\n{xref}\n%%EOF\n");
    return output.ToArray();
}

static void Check(bool success, string reason)
{
    if (!success) throw new InvalidOperationException(reason);
}

static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

static void ExpectPdf(PdfErrorCode code, Action action)
{
    try { action(); }
    catch (PdfException error) when (error.Code == code) { return; }
    throw new InvalidOperationException($"Expected {code}.");
}
