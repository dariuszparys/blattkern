using System.IO.Compression;
using System.Text;
using Blattkern;

internal static class AttachmentFilterChecks
{
    internal static void Run()
    {
        TestLzw();
        foreach (var filter in new[] { "/ASCIIHexDecode", "/AHx" })
            CheckBytes(filter, "00 fF\na>"u8.ToArray(), [0, 0xff, 0xa0]);
        foreach (var filter in new[] { "/ASCII85Decode", "/A85" })
            CheckBytes(filter, "z s+#S!\nb5M~>"u8.ToArray(), [0, 0, 0, 0, 0xff, 0x80, 0x7f, 0, 0xca, 0xfe]);
        CheckBytes("/A85", "~>"u8.ToArray(), []);

        byte[] armoredFlate = "789c6b60f80f0002820180>"u8.ToArray();
        CheckBytes("[/AHx /Fl] /DecodeParms [null << /Predictor 1 >>]", armoredFlate, [0x80, 0, 0xff]);
        CheckBytes("[/AHx /Fl] /DecodeParms null", armoredFlate, [0x80, 0, 0xff]);
        CheckError("[/AHx /Fl] /DecodeParms << /Predictor 1 >>", armoredFlate, PdfErrorCode.MalformedPdf);
        CheckError("[/AHx /Fl] /DecodeParms [null]", armoredFlate, PdfErrorCode.MalformedPdf);
        CheckBytes("[4 0 R]", Convert.FromHexString("789c6b60f80f0002820180"), [0x80, 0, 0xff]);
        byte[] binary = [0xff, 0];
        byte[] encoded = binary;
        for (int i = 0; i < 8; i++) encoded = Encoding.ASCII.GetBytes(Convert.ToHexString(encoded) + ">");
        CheckBytes("[" + string.Join(" ", Enumerable.Repeat("/AHx", 8)) + "]", encoded, binary);
        CheckError("[" + string.Join(" ", Enumerable.Repeat("/AHx", 9)) + "]", encoded, PdfErrorCode.LimitExceeded);

        CheckError("/RunLengthDecode", [0x80], PdfErrorCode.UnsupportedFeature);
        CheckError("/AHx", "414"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("/AHx", "41"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("/A85", "!!!"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("/A85", "!!!!!"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("/AHx", "0Q>"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("/A85", "u~>"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("/A85", "uuuuu~>"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("[/AHx /Fl]", "789c6b60f80f00028201>"u8.ToArray(), PdfErrorCode.MalformedPdf);
        CheckError("[/AHx /Fl]", "789c6b60f80f000282018000>"u8.ToArray(), PdfErrorCode.MalformedPdf);
        // A zlib header that asks for a preset dictionary, which the runtime reports with a non-public exception type.
        CheckError("/FlateDecode", [0x78, 0x20, 0, 0, 0, 1, 0x03, 0], PdfErrorCode.MalformedPdf);
        TestMissingChecksum();
        TestEarlyAsciiTerminator();
        TestFileSelection();
    }

    private static void TestEarlyAsciiTerminator()
    {
        // The downstream ASCIIHex filter is already finished when the upstream
        // Flate decoder reaches its checksum several output buffers later.
        using var encoded = new MemoryStream();
        using (var zlib = new ZLibStream(encoded, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write("ab>"u8);
            zlib.Write(new byte[32 * 1024]);
        }
        byte[] valid = encoded.ToArray();
        CheckBytes("[/Fl /AHx]", valid, [0xab]);
        CheckError("[/Fl /AHx]", [.. valid, 0xff], PdfErrorCode.MalformedPdf);
        valid[^1] ^= 0xff;
        CheckError("[/Fl /AHx]", valid, PdfErrorCode.MalformedPdf);
    }

    // ZUGFeRD.PDF-csharp ends the invoice attachment after the last DEFLATE block, without the Adler-32 checksum.
    private static void TestMissingChecksum()
    {
        var noise = new byte[20_000];
        new Random(7).NextBytes(noise);
        // The checksums of "A" (00 42 00 42) and of the second invoice (53 E1 07 53) repeat their first bytes at the end.
        byte[][] contents = [[], [0x80, 0, 0xff], "A"u8.ToArray(), "<Invoice>104</Invoice>"u8.ToArray(), "<Invoice>1.356,60 EUR</Invoice>"u8.ToArray(), noise,
            [.. noise, .. new byte[40_000], .. noise]];
        foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.SmallestSize })
        foreach (var content in contents)
        {
            using var buffer = new MemoryStream();
            using (var zlib = new ZLibStream(buffer, level, leaveOpen: true)) zlib.Write(content);
            // The runtime writes nothing at all for empty data.
            byte[] complete = content.Length == 0 ? [0x78, 0x9c, 3, 0, 0, 0, 0, 1] : buffer.ToArray();
            byte[] missing = complete[..^4];
            foreach (var (filters, armor) in new[] { ("/FlateDecode", false), ("[/AHx /Fl]", true) })
            {
                byte[] Encode(byte[] data) => armor ? Encoding.ASCII.GetBytes(Convert.ToHexString(data) + ">") : data;
                CheckBytes(filters, Encode(complete), content);
                CheckBytes(filters, Encode(missing), content);
                // A partial or wrong checksum and data that stops before the end of the last block stay damage.
                for (int kept = 1; kept < 4; kept++)
                    CheckError(filters, Encode(complete[..^kept]), PdfErrorCode.MalformedPdf);
                CheckError(filters, Encode([.. complete[..^1], (byte)(complete[^1] ^ 1)]), PdfErrorCode.MalformedPdf);
                CheckError(filters, Encode([.. complete, 0]), PdfErrorCode.MalformedPdf);
                for (int length = missing.Length - 1; length >= Math.Max(0, missing.Length - 40); length--)
                    CheckTruncated(filters, Encode(missing[..length]), content);
                for (int length = 0; length < missing.Length; length += Math.Max(1, missing.Length / 40))
                    CheckTruncated(filters, Encode(missing[..length]), content);
            }
        }
    }

    private static void CheckTruncated(string filters, byte[] encoded, byte[] content)
    {
        CheckError(filters, encoded, PdfErrorCode.MalformedPdf);
        // What was copied before the failure is a correct prefix, without bytes decoded from the supplied checksum.
        using var document = Open(filters, encoded);
        using var output = new MemoryStream();
        Expect(PdfErrorCode.MalformedPdf, () => document.CopyAttachmentTo(document.ListAttachments().Single().Handle, output));
        if (!content.AsSpan().StartsWith(output.ToArray()))
            throw new InvalidDataException($"A truncated attachment with {filters} delivered wrong bytes.");
    }

    private static void TestLzw()
    {
        // ISO 32000-1 §7.4.4.2, Examples 1 and 2. Includes reference to a phrase still being built.
        byte[] sample = Convert.FromHexString("800B6050220C0C8501");
        CheckBytes("/LZWDecode", sample, "-----A---B"u8.ToArray());
        CheckBytes("[/AHx /LZW]", Encoding.ASCII.GetBytes(Convert.ToHexString(sample) + ">"), "-----A---B"u8.ToArray());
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
            CheckBytes(FormattableString.Invariant($"/LZW /DecodeParms << /EarlyChange {earlyChange} >>"), bytes.ToArray(), expected);
        }
        CheckError("/LZWDecode /DecodeParms << /Predictor 2 >>", sample, PdfErrorCode.UnsupportedFeature);
        CheckError("/LZW /DecodeParms << /EarlyChange 2 >>", sample, PdfErrorCode.MalformedPdf);
        CheckError("/LZW", sample[..^1], PdfErrorCode.MalformedPdf);
    }

    private static void CheckBytes(string filters, byte[] encoded, byte[] expected)
    {
        using var document = Open(filters, encoded);
        var handle = document.ListAttachments().Single().Handle;
        using var output = new MemoryStream();
        document.CopyAttachmentTo(handle, output);
        if (!output.ToArray().AsSpan().SequenceEqual(expected) ||
            !document.ReadAttachment(handle).Span.SequenceEqual(expected) ||
            document.ReadEmbeddedFile(handle) is not { } payload || !payload.Span.SequenceEqual(expected))
            throw new InvalidDataException($"Incorrect attachment bytes with {filters}.");
    }

    private static void CheckError(string filters, byte[] encoded, PdfErrorCode expected)
    {
        using var document = Open(filters, encoded);
        var handle = document.ListAttachments().Single().Handle;
        Expect(expected, () => document.CopyAttachmentTo(handle, Stream.Null));
        Expect(expected, () => document.ReadAttachment(handle));
        Expect(expected, () => document.ReadEmbeddedFile(handle));
    }

    private static PdfDocument Open(string filters, byte[] encoded)
    {
        string data = Encoding.Latin1.GetString(encoded);
        return PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /AF [2 0 R] >>",
            "<< /Type /Filespec /F (sample.txt) /EF << /F 3 0 R >> >>",
            FormattableString.Invariant($"<< /Type /EmbeddedFile /Filter {filters} /Length {encoded.Length} >>\nstream\n{data}\nendstream"),
            "/FlateDecode", // Object 4 may be used as an indirect filter.
        ]));
    }

    private static void TestFileSelection()
    {
        using var document = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /AF [2 0 R 3 0 R] >>",
            "<< /Type /Filespec /F (external.txt) >>",
            "<< /Type /Filespec /F (alternate.txt) /EF << /F 4 0 R /UF 5 0 R >> >>",
            TestPdfFile.Stream("standard"),
            TestPdfFile.Stream("unicode"),
        ]));
        var files = document.ListFileSpecifications();
        var external = files[0].Handle;
        if (document.ReadEmbeddedFile(external) is not null)
            throw new InvalidDataException("An external-only Filespec returned an embedded payload.");
        Expect(PdfErrorCode.MalformedPdf, () => document.ReadAttachment(external));
        Expect(PdfErrorCode.MalformedPdf, () => document.CopyAttachmentTo(external, Stream.Null));
        var alternate = files[1].Handle;
        if (document.ReadEmbeddedFile(alternate) is not { } preferred || !preferred.Span.SequenceEqual("unicode"u8))
            throw new InvalidDataException("ReadEmbeddedFile did not select /EF/UF.");
        Expect(PdfErrorCode.UnsupportedFeature, () => document.ReadAttachment(alternate));
        Expect(PdfErrorCode.UnsupportedFeature, () => document.CopyAttachmentTo(alternate, Stream.Null));
    }

    private static void Expect(PdfErrorCode expected, Action action)
    {
        try { action(); }
        catch (PdfException error) when (error.Code == expected) { return; }
        throw new InvalidDataException($"Expected {expected}.");
    }
}
