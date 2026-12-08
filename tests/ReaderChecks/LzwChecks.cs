using System.Text;
using Blattkern;

internal static class LzwChecks
{
    internal static void Run()
    {
        // ISO 32000-1 §7.4.4.2, Examples 1 and 2. Includes reference to a phrase still being built.
        byte[] sample = Convert.FromHexString("800B6050220C0C8501");
        Check(sample, "", "-----A---B"u8.ToArray());
        foreach (int earlyChange in new[] { 0, 1 })
        {
            // Explicit-width literal codes cross each transition, then reset to nine bits mid-stream.
            var bytes = new List<byte>();
            int pending = 0, bits = 0;
            void Code(int code, int width)
            {
                pending = (pending << width) | code;
                bits += width;
                while (bits >= 8)
                {
                    bits -= 8;
                    bytes.Add((byte)(pending >> bits));
                    pending &= (1 << bits) - 1;
                }
            }
            var expected = new byte[2001];
            Code(256, 9);
            for (int i = 0; i < 2000; i++)
            {
                int width = i < 255 - earlyChange ? 9 : i < 767 - earlyChange ? 10 : i < 1791 - earlyChange ? 11 : 12;
                expected[i] = (byte)i;
                Code(expected[i], width);
            }
            Code(256, 12);
            Code(expected[^1] = 123, 9);
            Code(257, 9);
            if (bits != 0) bytes.Add((byte)(pending << (8 - bits)));
            Check(bytes.ToArray(), FormattableString.Invariant($"/EarlyChange {earlyChange}"), expected);
        }
        using var predictor = Open(sample, "/Predictor 2");
        try
        {
            predictor.ReadEmbeddedFile(predictor.ListFileSpecifications().Single().Handle);
            throw new InvalidDataException("Accepted an unsupported LZW predictor.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.UnsupportedFeature) { }
    }

    private static void Check(byte[] encoded, string settings, byte[] expected)
    {
        using var document = Open(encoded, settings);
        var handle = document.ListFileSpecifications().Single().Handle;
        if (document.ReadEmbeddedFile(handle) is not { } payload || !payload.Span.SequenceEqual(expected))
            throw new InvalidDataException("Incorrect LZW attachment bytes.");
        try
        {
            document.ReadAttachment(handle);
            throw new InvalidDataException("The strict legacy attachment API accepted LZW.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.UnsupportedFeature) { }
    }

    private static PdfDocument Open(byte[] encoded, string settings)
    {
        string data = Encoding.Latin1.GetString(encoded);
        return PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /AF [2 0 R] >>",
            "<< /Type /Filespec /F (sample.txt) /EF << /F 3 0 R >> >>",
            FormattableString.Invariant($"<< /Type /EmbeddedFile /Filter /LZWDecode /DecodeParms << {settings} >> /Length {encoded.Length} >>\nstream\n{data}\nendstream"),
        ]));
    }
}
