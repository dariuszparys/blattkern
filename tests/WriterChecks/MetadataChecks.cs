using System.Globalization;
using System.Xml.Linq;
using Blattkern;

internal static class MetadataChecks
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace Id = "http://www.aiim.org/pdfa/ns/id/";

    internal static void Run()
    {
        var metadata = new PdfA3Metadata
        {
            Title = "Δ <test> & \"quote\" ' ]]> 🧪\r\n\t",
            Author = "李 & Müller\r</rdf:li>",
            CreationTime = new DateTimeOffset(2026, 6, 5, 1, 2, 3, TimeSpan.FromMinutes(345)).AddTicks(1234567),
            ModificationTime = new DateTimeOffset(2026, 6, 6, 4, 5, 6, TimeSpan.FromMinutes(-210))
        };
        byte[] expected = metadata.CreateXmp();
        var description = Read(expected);
        var title = description.Element(Dc + "title")!.Element(Rdf + "Alt")!.Elements(Rdf + "li").Single();
        var author = description.Element(Dc + "creator")!.Element(Rdf + "Seq")!.Elements(Rdf + "li").Single();
        Check((string?)title.Attribute(XNamespace.Xml + "lang") == "x-default" && title.Value == metadata.Title &&
            author.Value == metadata.Author, "XMP text did not round-trip.");
        Check(description.Element(Xmp + "CreateDate")?.Value == "2026-06-05T01:02:03.1234567+05:45" &&
            description.Element(Xmp + "ModifyDate")?.Value == "2026-06-06T04:05:06-03:30", "XMP dates changed.");
        Check(!Read(new PdfA3Metadata().CreateXmp()).HasElements, "Unexpected default properties.");
        Check(Read(new PdfA3Metadata { Title = "" }.CreateXmp()).Descendants(Rdf + "li").Single().Value == "",
            "An empty title was lost.");

        var savedCulture = CultureInfo.CurrentCulture;
        string? savedZone = Environment.GetEnvironmentVariable("TZ");
        try
        {
            foreach (var (culture, zone) in new[] { ("ar-SA", "Pacific/Auckland"), ("de-DE", "America/New_York") })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                Environment.SetEnvironmentVariable("TZ", zone);
                TimeZoneInfo.ClearCachedData();
                Check(metadata.CreateXmp().AsSpan().SequenceEqual(expected), "XMP depends on culture or local time.");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = savedCulture;
            Environment.SetEnvironmentVariable("TZ", savedZone);
            TimeZoneInfo.ClearCachedData();
        }

        foreach (string invalid in new[] { "\0", "\u0001", "\uFFFE", "\uFFFF", "\uD800", "\uDC00" })
        {
            try { (metadata with { Author = invalid }).CreateXmp(); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("Accepted invalid XML text.");
        }

        const int limit = 4 << 20;
        var sample = metadata with { Title = "a" };
        int available = limit - sample.CreateXmp().Length + 1;
        // Each ampersand takes five bytes, each euro sign three.
        string boundary = new string('&', available / 8) + new string('€', available / 8) + new string('x', available % 8);
        Check((sample with { Title = boundary }).CreateXmp().Length == limit, "Exact XMP limit.");
        try { (sample with { Title = boundary + "x" }).CreateXmp(); }
        catch (PdfException error) when (error.Code == PdfErrorCode.LimitExceeded) { return; }
        throw new InvalidOperationException("Accepted oversized encoded XMP.");
    }

    private static XElement Read(byte[] packet)
    {
        var document = XDocument.Load(new MemoryStream(packet), LoadOptions.PreserveWhitespace);
        Check(document.FirstNode is XProcessingInstruction { Target: "xpacket", Data: "begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"" } &&
            document.LastNode is XProcessingInstruction { Target: "xpacket", Data: "end=\"w\"" }, "Incomplete XMP wrapper.");
        var description = document.Element(XName.Get("xmpmeta", "adobe:ns:meta/"))!
            .Element(Rdf + "RDF")!.Elements(Rdf + "Description").Single();
        Check((string?)description.Attribute(Rdf + "about") == "" &&
            (string?)description.Attribute(Id + "part") == "3" &&
            (string?)description.Attribute(Id + "conformance") == "B", "Missing PDF/A-3b identification.");
        return description;
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }
}
