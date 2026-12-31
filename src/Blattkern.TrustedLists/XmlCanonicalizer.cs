using System.Text;
using System.Xml;

namespace Blattkern.TrustedLists;

/// <summary>Exclusive XML Canonicalization 1.0 without comments and without a list of inclusive prefixes.</summary>
internal static class XmlCanonicalizer
{
    /// <summary>Writes a document without one of its elements, or an element with its content.</summary>
    internal static void Write(XmlNode node, XmlElement? left, Stream output)
    {
        // The namespaces that the elements around the current one declare in the output.
        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        using var writer = new StreamWriter(output, new UTF8Encoding(false), 16384, leaveOpen: true);
        if (node is XmlDocument document)
        {
            bool afterRoot = false;
            foreach (XmlNode child in document.ChildNodes)
            {
                if (child is XmlElement root)
                {
                    WriteElement(root, left, declared, writer);
                    afterRoot = true;
                }
                else if (child is XmlProcessingInstruction instruction)
                {
                    if (afterRoot) writer.Write('\n');
                    WriteInstruction(instruction, writer);
                    if (!afterRoot) writer.Write('\n');
                }
            }
        }
        else WriteElement((XmlElement)node, left, declared, writer);
    }

    private static void WriteElement(XmlElement element, XmlElement? left, Dictionary<string, string> declared, StreamWriter writer)
    {
        writer.Write('<');
        writer.Write(element.Name);

        var attributes = new List<XmlAttribute>();
        var used = new SortedDictionary<string, string>(StringComparer.Ordinal) { [element.Prefix] = element.NamespaceURI };
        foreach (XmlAttribute attribute in element.Attributes)
        {
            if (attribute.NamespaceURI == "http://www.w3.org/2000/xmlns/") continue;
            attributes.Add(attribute);
            if (attribute.Prefix.Length > 0) used[attribute.Prefix] = attribute.NamespaceURI;
        }
        List<(string Prefix, string? Uri)>? outer = null;
        foreach (var (prefix, uri) in used)
        {
            if (prefix == "xml") continue;
            string? known = declared.GetValueOrDefault(prefix);
            if ((known ?? "") == uri) continue;
            writer.Write(prefix.Length == 0 ? " xmlns" : " xmlns:");
            writer.Write(prefix);
            WriteAttributeValue(uri, writer);
            (outer ??= []).Add((prefix, known));
            declared[prefix] = uri;
        }
        attributes.Sort(static (a, b) => string.CompareOrdinal(a.NamespaceURI, b.NamespaceURI) is var order and not 0
            ? order : string.CompareOrdinal(a.LocalName, b.LocalName));
        foreach (var attribute in attributes)
        {
            writer.Write(' ');
            writer.Write(attribute.Name);
            WriteAttributeValue(attribute.Value, writer);
        }
        writer.Write('>');

        for (var child = element.FirstChild; child is not null; child = child.NextSibling)
            switch (child)
            {
                case XmlElement inner:
                    if (inner != left) WriteElement(inner, left, declared, writer);
                    break;
                case XmlProcessingInstruction instruction:
                    WriteInstruction(instruction, writer);
                    break;
                case XmlComment:
                    break;
                case XmlCharacterData text:
                    WriteText(text.Value!, writer);
                    break;
            }

        foreach (var (prefix, uri) in outer ?? [])
            if (uri is null) declared.Remove(prefix);
            else declared[prefix] = uri;
        writer.Write("</");
        writer.Write(element.Name);
        writer.Write('>');
    }

    private static void WriteInstruction(XmlProcessingInstruction instruction, StreamWriter writer)
    {
        writer.Write("<?");
        writer.Write(instruction.Target);
        if (instruction.Data.Length > 0)
        {
            writer.Write(' ');
            writer.Write(instruction.Data);
        }
        writer.Write("?>");
    }

    private static void WriteAttributeValue(string value, StreamWriter writer)
    {
        writer.Write("=\"");
        foreach (char c in value)
            switch (c)
            {
                case '&': writer.Write("&amp;"); break;
                case '<': writer.Write("&lt;"); break;
                case '"': writer.Write("&quot;"); break;
                case '\t': writer.Write("&#x9;"); break;
                case '\n': writer.Write("&#xA;"); break;
                case '\r': writer.Write("&#xD;"); break;
                default: writer.Write(c); break;
            }
        writer.Write('"');
    }

    private static void WriteText(string value, StreamWriter writer)
    {
        foreach (char c in value)
            switch (c)
            {
                case '&': writer.Write("&amp;"); break;
                case '<': writer.Write("&lt;"); break;
                case '>': writer.Write("&gt;"); break;
                case '\r': writer.Write("&#xD;"); break;
                default: writer.Write(c); break;
            }
    }
}
