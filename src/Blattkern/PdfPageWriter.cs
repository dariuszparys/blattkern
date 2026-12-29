using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Blattkern;

internal sealed class PdfPageWriter(MemoryStream output)
{
    private const int MaxOutputBytes = 32 << 20;
    private readonly List<int> offsets = [0]; // Object 0 is free.

    internal static byte[] Write(IReadOnlyList<PdfPageBuilder> pages)
    {
        using var output = new MemoryStream();
        new PdfPageWriter(output).WriteDocument(pages);
        return output.ToArray();
    }

    private void WriteDocument(IReadOnlyList<PdfPageBuilder> pages)
    {
        WriteBytes(output, Encoding.Latin1.GetBytes("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n"));
        WriteObject("<< /Type /Catalog /Pages 2 0 R >>");
        var kids = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
            kids.Append(CultureInfo.InvariantCulture, $" {PageObjectNumber(i)} 0 R");
        WriteObject(FormattableString.Invariant($"<< /Type /Pages /Count {pages.Count} /Kids [{kids} ] >>"));

        // The links and then the fonts follow all page/content pairs. Number the fonts in order of first use.
        int nextLinkNumber = PageObjectNumber(pages.Count);
        int firstFontNumber = nextLinkNumber + pages.Sum(page => page.Links.Count);
        var fonts = new List<PdfPageFont>();
        for (int i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var (content, resources) = EncodePage(page, fonts, firstFontNumber);
            int contentNumber = PageObjectNumber(i) + 1;
            var annotations = new StringBuilder();
            foreach (var _ in page.Links)
                annotations.Append(CultureInfo.InvariantCulture, $"{(annotations.Length == 0 ? " /Annots [" : " ")}{nextLinkNumber++} 0 R");
            if (annotations.Length > 0) annotations.Append(']');
            WriteObject(FormattableString.Invariant(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {page.Width:0.######} {page.Height:0.######}] /Resources {resources} /Contents {contentNumber} 0 R{annotations} >>"));
            WriteStream(content);
        }
        WriteLinks(pages);
        foreach (var font in fonts) font.WriteObjects(this);

        int xrefOffset = (int)output.Position;
        // Both trailer identifiers of a first revision use the same digest of its header and objects.
        byte[] digest = SHA256.HashData(output.GetBuffer().AsSpan(0, xrefOffset));
        string id = Convert.ToHexString(digest.AsSpan(0, 16));
        WriteAscii(FormattableString.Invariant($"xref\n0 {offsets.Count}\n0000000000 65535 f \n"));
        for (int i = 1; i < offsets.Count; i++)
            WriteAscii(FormattableString.Invariant($"{offsets[i]:D10} 00000 n \n"));
        WriteAscii(FormattableString.Invariant(
            $"trailer\n<< /Size {offsets.Count} /Root 1 0 R /ID [<{id}> <{id}>] >>\nstartxref\n{xrefOffset}\n%%EOF\n"));
    }

    private void WriteLinks(IReadOnlyList<PdfPageBuilder> pages)
    {
        var numbers = new Dictionary<PdfPageBuilder, int>();
        for (int i = 0; i < pages.Count; i++) numbers.Add(pages[i], PageObjectNumber(i));
        // Without /Border, viewers draw a frame. PDF/A requires the Print flag. The null zoom keeps the reader's setting.
        foreach (var (area, target) in pages.SelectMany(page => page.Links))
            WriteObject(FormattableString.Invariant(
                $"<< /Type /Annot /Subtype /Link /Rect [{area.Left:0.######} {area.Bottom:0.######} {area.Right:0.######} {area.Top:0.######}] /Border [0 0 0] /F 4 /Dest [{numbers[target]} 0 R /XYZ 0 {target.Height:0.######} null] >>"));
    }

    internal void WriteObject(string value)
    {
        BeginObject();
        WriteAscii(value);
        WriteBytes(output, "\nendobj\n"u8);
    }

    internal void WriteStream(ReadOnlySpan<byte> bytes, string extraEntries = "")
    {
        const string filter = " /Filter /FlateDecode";
        if (bytes.Length > filter.Length)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(bytes.Length);
            try
            {
                int length = PdfFlate.Encode(bytes, buffer.AsSpan(0, bytes.Length));
                if (length > 0 && length + filter.Length + Digits(length) < bytes.Length + Digits(bytes.Length))
                {
                    WriteStreamObject(buffer.AsSpan(0, length), extraEntries + filter);
                    return;
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
        WriteStreamObject(bytes, extraEntries);

        static int Digits(int length) => length.ToString(CultureInfo.InvariantCulture).Length;
    }

    private void WriteStreamObject(ReadOnlySpan<byte> bytes, string extraEntries)
    {
        BeginObject();
        WriteAscii(FormattableString.Invariant($"<< /Length {bytes.Length}{extraEntries} >>\nstream\n"));
        WriteBytes(output, bytes);
        WriteBytes(output, "\nendstream\nendobj\n"u8);
    }

    private void BeginObject()
    {
        int number = offsets.Count;
        offsets.Add((int)output.Position);
        WriteAscii(FormattableString.Invariant($"{number} 0 obj\n"));
    }

    private void WriteAscii(string text) => WriteBytes(output, Encoding.ASCII.GetBytes(text));

    internal static void WriteBytes(MemoryStream output, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxOutputBytes - output.Position)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Finished PDF exceeds the 32 MiB output limit.");
        output.Write(bytes);
    }

    private static int PageObjectNumber(int index) => 3 + 2 * index;

    private static (byte[] Content, string Resources) EncodePage(PdfPageBuilder page, List<PdfPageFont> fonts, int firstFontNumber)
    {
        if (page.Operations.Count == 0) return ([], "<< >>");
        var content = new StringBuilder("0 G 0 J\n"); // Black stroke, flat line caps. The default fill is black.
        var pageFonts = new List<PdfPageFont>();
        foreach (var operation in page.Operations)
        {
            switch (operation)
            {
                case PdfLineSegment line:
                    content.Append(CultureInfo.InvariantCulture,
                        $"{line.StrokeWidth:0.######} w {line.X1:0.######} {line.Y1:0.######} m {line.X2:0.######} {line.Y2:0.######} l S\n");
                    break;
                case PdfTextRun run:
                    var font = fonts.Find(f => f.Handle == run.Font);
                    if (font is null)
                    {
                        font = new PdfPageFont(run.Font, fonts.Count, firstFontNumber);
                        fonts.Add(font);
                    }
                    if (!pageFonts.Contains(font)) pageFonts.Add(font);
                    content.Append(CultureInfo.InvariantCulture,
                        $"BT /{font.ResourceName} {run.PointSize:0.######} Tf 1 0 0 1 {run.X:0.######} {run.BaselineY:0.######} Tm <");
                    font.AppendCodes(content, run.Text);
                    content.Append("> Tj ET\n");
                    break;
            }
        }

        string resources = "<< >>";
        if (pageFonts.Count > 0)
        {
            var entries = new StringBuilder("<< /Font <<");
            foreach (var font in pageFonts)
                entries.Append(CultureInfo.InvariantCulture, $" /{font.ResourceName} {font.ObjectNumber} 0 R");
            resources = entries.Append(" >> >>").ToString();
        }
        return (Encoding.ASCII.GetBytes(content.ToString()), resources);
    }
}
