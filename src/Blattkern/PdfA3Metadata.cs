using System.Globalization;
using System.Text;
using System.Xml;

namespace Blattkern;

/// <summary>Standard XMP properties for a new PDF/A-3b document. Null properties are omitted.</summary>
public sealed record PdfA3Metadata
{
    internal const int MaxPacketBytes = 4 << 20;
    private const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private const string Dc = "http://purl.org/dc/elements/1.1/";
    private const string Xmp = "http://ns.adobe.com/xap/1.0/";
    private const string PdfAid = "http://www.aiim.org/pdfa/ns/id/";

    public string? Title { get; init; }
    public string? Author { get; init; }
    public DateTimeOffset? CreationTime { get; init; }
    public DateTimeOffset? ModificationTime { get; init; }

    /// <summary>Creates a complete UTF-8 XMP packet, preserving explicit offsets and fractional seconds.</summary>
    /// <exception cref="ArgumentException">Text contains invalid XML 1.0 characters or malformed UTF-16.</exception>
    /// <exception cref="PdfException">The encoded packet exceeds 4 MiB.</exception>
    public byte[] CreateXmp()
    {
        using var packet = new PacketStream();
        using (var xml = XmlWriter.Create(packet, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false, true),
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize,
        }))
        {
            xml.WriteProcessingInstruction("xpacket", "begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"");
            xml.WriteStartElement("x", "xmpmeta", "adobe:ns:meta/");
            xml.WriteStartElement("rdf", "RDF", Rdf);
            xml.WriteStartElement("rdf", "Description", Rdf);
            xml.WriteAttributeString("rdf", "about", Rdf, "");
            xml.WriteAttributeString("pdfaid", "part", PdfAid, "3");
            xml.WriteAttributeString("pdfaid", "conformance", PdfAid, "B");
            if (Title is not null)
            {
                xml.WriteStartElement("dc", "title", Dc);
                xml.WriteStartElement("rdf", "Alt", Rdf);
                xml.WriteStartElement("rdf", "li", Rdf);
                xml.WriteAttributeString("xml", "lang", null, "x-default");
                xml.WriteString(Title);
                xml.WriteEndElement();
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            if (Author is not null)
            {
                xml.WriteStartElement("dc", "creator", Dc);
                xml.WriteStartElement("rdf", "Seq", Rdf);
                xml.WriteElementString("rdf", "li", Rdf, Author);
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            if (CreationTime is { } created)
                xml.WriteElementString("xmp", "CreateDate", Xmp, Date(created));
            if (ModificationTime is { } modified)
                xml.WriteElementString("xmp", "ModifyDate", Xmp, Date(modified));
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteProcessingInstruction("xpacket", "end=\"w\"");
        }
        return packet.ToArray();
    }

    private static string Date(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);

    // Bound the XML writer's output as it escapes and encodes the caller's text.
    private sealed class PacketStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count > MaxPacketBytes - Position)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Encoded XMP packet exceeds 4 MiB.");
            base.Write(buffer, offset, count);
        }
    }
}
