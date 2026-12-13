using System.IO.Compression;
using Blattkern;

internal static class StreamCompressionChecks
{
    internal static void Run()
    {
        // A run of 31 identical bytes takes 10 bytes in zlib and 21 for the
        // filter. Keep the raw stream on a tie, compress the next byte.
        CheckStream([], false);
        CheckStream([0, 0, 0, 1], false);
        CheckStream(new byte[30], false);
        CheckStream(new byte[31], false);
        CheckStream(new byte[32], true);
        byte[] noisy = new byte[65536];
        new Random(43).NextBytes(noisy);
        CheckStream(noisy, false);

        byte[] literals = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        // A 79-byte payload plus the 21-byte filter wins by the one digit saved on /Length.
        CheckStream([.. literals[..69], .. new byte[30]], false);
        CheckStream([.. literals[..69], .. new byte[31]], true);

        // All literals, overlapping copies, the 258-byte length boundary and
        // distances on either side of the 32 KiB sliding window.
        foreach (int distance in new[] { 1, 2, 3, 4, 5, 257, 258, 259, 16385, 32767, 32768, 32769 })
        {
            byte[] pattern = new byte[distance];
            literals.AsSpan(0, Math.Min(distance, literals.Length)).CopyTo(pattern);
            CheckStream([.. pattern, .. pattern, .. pattern, .. literals, .. literals, .. new byte[1024]], true);
        }
    }

    private static void CheckStream(byte[] input, bool compress)
    {
        using var output = new MemoryStream();
        new PdfPageWriter(output).WriteStream(input);
        byte[] obj = output.ToArray();
        int start = obj.AsSpan().IndexOf("\nstream\n"u8) + 8;
        int length = obj.Length - start - "\nendstream\nendobj\n"u8.Length;
        string filter = compress ? " /Filter /FlateDecode" : "";
        string header = FormattableString.Invariant($"1 0 obj\n<< /Length {length}{filter} >>\nstream\n");
        if (!obj.AsSpan().StartsWith(System.Text.Encoding.ASCII.GetBytes(header)) ||
            !obj.AsSpan().EndsWith("\nendstream\nendobj\n"u8))
            throw new InvalidDataException($"Wrong stream framing or filter for {input.Length} bytes.");
        if (!compress)
        {
            if (!obj.AsSpan(start, length).SequenceEqual(input))
                throw new InvalidDataException("A raw stream changed.");
            return;
        }

        using var source = new MemoryStream(obj, start, length);
        using var inflater = new ZLibStream(source, CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        inflater.CopyTo(decoded);
        if (!decoded.ToArray().AsSpan().SequenceEqual(input))
            throw new InvalidDataException($"Flate round trip failed for {input.Length} bytes.");
    }
}
