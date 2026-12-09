using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Blattkern;

internal static class PdfPageWriter
{
    private const int MaxOutputBytes = 32 << 20;

    internal static byte[] Write(IReadOnlyList<PdfPageBuilder> pages)
    {
        using var output = new MemoryStream();
        // Object 0 is free. The catalog and page tree are followed by a page/content pair per page.
        var offsets = new int[3 + 2 * pages.Count];
        WriteBytes(output, Encoding.Latin1.GetBytes("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n"));
        BeginObject(1);
        WriteBytes(output, "<< /Type /Catalog /Pages 2 0 R >>\nendobj\n"u8);
        BeginObject(2);
        var kids = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
            kids.Append(CultureInfo.InvariantCulture, $" {PageObjectNumber(i)} 0 R");
        WriteAscii(FormattableString.Invariant($"<< /Type /Pages /Count {pages.Count} /Kids [{kids} ] >>\nendobj\n"));

        for (int i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            int pageNumber = PageObjectNumber(i);
            int contentNumber = pageNumber + 1;
            BeginObject(pageNumber);
            WriteAscii(FormattableString.Invariant(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {page.Width:0.######} {page.Height:0.######}] /Resources << >> /Contents {contentNumber} 0 R >>\nendobj\n"));

            var content = EncodeContent(page.Lines);
            BeginObject(contentNumber);
            WriteAscii(FormattableString.Invariant($"<< /Length {content.Length} >>\nstream\n"));
            WriteBytes(output, content);
            WriteBytes(output, "\nendstream\nendobj\n"u8);
        }

        int xrefOffset = (int)output.Position;
        // Both trailer identifiers of a first revision use the same digest of its header and objects.
        byte[] digest = SHA256.HashData(output.GetBuffer().AsSpan(0, xrefOffset));
        string id = Convert.ToHexString(digest.AsSpan(0, 16));
        WriteAscii(FormattableString.Invariant($"xref\n0 {offsets.Length}\n0000000000 65535 f \n"));
        for (int i = 1; i < offsets.Length; i++)
            WriteAscii(FormattableString.Invariant($"{offsets[i]:D10} 00000 n \n"));
        WriteAscii(FormattableString.Invariant(
            $"trailer\n<< /Size {offsets.Length} /Root 1 0 R /ID [<{id}> <{id}>] >>\nstartxref\n{xrefOffset}\n%%EOF\n"));
        return output.ToArray();

        void BeginObject(int number)
        {
            offsets[number] = (int)output.Position;
            WriteAscii(FormattableString.Invariant($"{number} 0 obj\n"));
        }

        void WriteAscii(string text) => WriteBytes(output, Encoding.ASCII.GetBytes(text));
    }

    internal static void WriteBytes(MemoryStream output, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxOutputBytes - output.Position)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Finished PDF exceeds the 32 MiB output limit.");
        output.Write(bytes);
    }

    private static int PageObjectNumber(int index) => 3 + 2 * index;

    private static byte[] EncodeContent(IReadOnlyList<PdfLineSegment> lines)
    {
        if (lines.Count == 0) return [];
        var content = new StringBuilder("0 G 0 J\n"); // Black stroke, flat line caps.
        foreach (var line in lines)
        {
            content.Append(CultureInfo.InvariantCulture,
                $"{line.StrokeWidth:0.######} w {line.X1:0.######} {line.Y1:0.######} m {line.X2:0.######} {line.Y2:0.######} l S\n");
        }
        return Encoding.ASCII.GetBytes(content.ToString());
    }
}
