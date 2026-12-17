using System.IO.Compression;
using System.Text;
using Blattkern;

internal static class InlineImageChecks
{
    private const string Header = "q 2 0 0 2 50 50 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /Fl ID\n";
    private const string End = "\nEI Q";
    private const string Text = "BT /F 10 Tf 10 20 Td ( EI ) Tj ET";

    internal static void Run()
    {
        string encoded = Compress([0x42]);
        string image = Header + encoded + End;
        foreach (var (other, images, text) in new[]
        {
            (image.Replace("/F /Fl", "/Filter [/FlateDecode]"), 2, ""),
            ("q BI /W 4 /H 1 /BPC 8 /CS /G ID  EI  EI Q", 2, ""),
            ("q BI /W 1 /H 1 /BPC 8 /CS /G /F /AHx ID 42> EI Q", 2, ""),
            ("q BI /W 1 /H 1 /BPC 8 /CS /G /F /A85 ID 67~> EI Q", 2, ""),
            (Text, 1, " EI "),
            ("% EI in a comment\n", 1, "")
        })
        foreach (bool split in new[] { false, true })
        {
            Check(image, other, split, images, text);
            Check(other, image, split, images, text);
        }

        // Stored DEFLATE blocks put literal instructions and fake delimiters on
        // both sides of the inflater's 8 KiB buffer boundary.
        string pixels = " EI Q BT /F 10 Tf (false) Tj ET BI 0 0 0 0 k " + new string('x', 8192) + " EI EI ";
        string stored = Compress(Encoding.ASCII.GetBytes(pixels), CompressionLevel.NoCompression);
        if (!stored.Contains(" EI Q BT", StringComparison.Ordinal)) throw new InvalidDataException("Missing marker in test data.");
        Check(Header.Replace("/W 1", $"/W {pixels.Length}") + stored + End, Text, false, 1, " EI ");
        // Adler-32 can itself end in PDF whitespace.
        Check(Header + Compress([9]) + "\r\n \tEI Q", Text, true, 1, " EI ");
        foreach (string bad in new[] { encoded[..^1], encoded[..^4], encoded + "x", encoded + encoded,
            encoded[..^1] + "!", "\u0078\u0020", "" })
            Reject(Header + bad + End + "\n" + Text, PdfErrorCode.MalformedPdf);
        Reject(Header + encoded, PdfErrorCode.MalformedPdf);
        Reject(Header + encoded + "EI Q", PdfErrorCode.MalformedPdf);
        Reject(Header + encoded + "\nEIxyz", PdfErrorCode.MalformedPdf);
        Reject(Header.Replace("/Fl ", "/DCT ") + "x" + End + "\n" + Text, PdfErrorCode.UnsupportedFeature);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            byte[] chunk = new byte[65536];
            for (int i = 0; i < 1024; i++) zlib.Write(chunk);
            zlib.WriteByte(0);
        }
        Reject(Header + Encoding.Latin1.GetString(compressed.ToArray()) + End, PdfErrorCode.LimitExceeded);
    }

    private static string Compress(byte[] pixels, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, level, true)) zlib.Write(pixels);
        return Encoding.Latin1.GetString(compressed.ToArray());
    }

    private static PdfDocument Open(string first, string? second = null)
    {
        string contents = second == null ? "4 0 R" : "[4 0 R 5 0 R]";
        return PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F 6 0 R >> >> /Contents {contents} >>",
            TestPdfFile.Stream(first), TestPdfFile.Stream(second ?? ""),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>"
        ], version: "1.7"));
    }

    private static void Check(string first, string second, bool split, int images, string text)
    {
        using var pdf = split ? Open(first, second) : Open(first + "\n" + second);
        var page = pdf.ReadPageEvidence().Single();
        if (page.Error != null || page.ImageCount != images || string.Concat(page.Glyphs.Select(g => g.Unicode)) != text ||
            (text.Length != 0 && (page.Glyphs[0].Start != new PdfPagePoint(10, 20) || page.Glyphs[0].PointSize != 10)))
            throw new InvalidDataException($"Incorrect page evidence after inline image. {page.ErrorMessage}");
        var findings = pdf.InspectPdfA3Carrier().Findings;
        if (text.Length == 0 ? findings.Count != 0 : findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }])
            throw new InvalidDataException("Unexpected inline image inspection findings.");
    }

    private static void Reject(string content, PdfErrorCode expected)
    {
        using var pdf = Open(content);
        try
        {
            var page = pdf.ReadPageEvidence().Single();
            if (page.Error != expected || page.Glyphs.Count != 0 || page.ImageCount != 0 || expected == PdfErrorCode.LimitExceeded)
                throw new InvalidDataException($"Expected an inline image page error of {expected}.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.LimitExceeded && error.Code == expected) { }
        try { pdf.InspectPdfA3Carrier(); }
        catch (PdfException error) when (error.Code == expected) { return; }
        throw new InvalidDataException($"Expected an inline image inspection error of {expected}.");
    }
}
