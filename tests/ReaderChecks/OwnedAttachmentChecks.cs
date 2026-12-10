using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Blattkern;

internal static class OwnedAttachmentChecks
{
    public static void Run(string fixtures)
    {
        byte[] carrier = File.ReadAllBytes(Path.Combine(fixtures, "classic-invoice.pdf"));
        byte[] original = File.ReadAllBytes(Path.Combine(fixtures, "factur-x.xml"));
        byte[] body = new byte[256 * 1024];
        new Random(431).NextBytes(body);
        foreach (bool flate in new[] { false, true })
        {
            byte[] encoded = flate ? Compress(stream => stream.Write(body)) : body;
            string filter = flate ? "/Filter /FlateDecode" : "";
            var (input, start) = WithPayload(carrier, encoded, filter);
            using var cancel = new CancellationTokenSource();
            using var stream = new CancelDuringRead(input, start + encoded.Length / 2);
            using var pdf = PdfDocument.Open(stream, leaveOpen: true);
            var file = pdf.ListAttachments().Single();
            if (file.DeclaredSize != 1) throw new InvalidDataException("Missing misleading size hint.");
            ReadOnlyMemory<byte> owned = pdf.ReadAttachment(file.Handle);
            if (!owned.Span.SequenceEqual(body)) throw new InvalidDataException("Decoded payload mismatch.");
            if (!flate && (!MemoryMarshal.TryGetArray(owned, out var array) || array.Array!.Length != body.Length))
                throw new InvalidDataException("Raw payload must use an exact-sized result buffer.");
            stream.Cancel = cancel;
            Expect<OperationCanceledException>(() => pdf.ReadAttachment(file.Handle, cancel.Token));
            using var other = PdfDocument.Open(carrier);
            Expect<ArgumentException>(() => other.ReadAttachment(file.Handle));
            pdf.Dispose();
            Expect<ObjectDisposedException>(() => pdf.ReadAttachment(file.Handle));
            input.AsSpan().Clear();
            if (!owned.Span.SequenceEqual(body)) throw new InvalidDataException("Result aliases the source or a pooled buffer.");

            // A complete zlib member for zero bytes (header, final block, Adler-32).
            var empty = WithPayload(carrier, flate ? [0x78, 0x9c, 3, 0, 0, 0, 0, 1] : [], filter);
            using var emptyPdf = PdfDocument.Open(empty.Pdf);
            if (!emptyPdf.ReadAttachment(emptyPdf.ListAttachments().Single().Handle).IsEmpty)
                throw new InvalidDataException("Expected an empty attachment.");
        }

        using var compressed = PdfDocument.Open(Path.Combine(fixtures, "reader", "object-stream.pdf"));
        var noSize = compressed.ListAttachments().Single();
        if (noSize.DeclaredSize != null || !compressed.ReadAttachment(noSize.Handle).Span.SequenceEqual(original))
            throw new InvalidDataException("Flate extraction must work without /Params/Size.");
        using var unsupported = PdfDocument.Open(Path.Combine(fixtures, "reader", "unsupported-payload.pdf"));
        ExpectPdf(PdfErrorCode.UnsupportedFeature, () => unsupported.ReadAttachment(unsupported.ListAttachments().Single().Handle));
        using var truncated = PdfDocument.Open(WithPayload(carrier, original, "", original.Length - 6).Pdf);
        ExpectPdf(PdfErrorCode.MalformedPdf, () => truncated.ReadAttachment(truncated.ListAttachments().Single().Handle));
        CheckStreamingChain(carrier, body);

        const int limit = 64 << 20;
        byte[] zeros = new byte[64 << 10];
        foreach (bool extraByte in new[] { false, true })
        {
            byte[] encoded = Compress(output =>
            {
                for (int i = 0; i < limit; i += zeros.Length) output.Write(zeros);
                if (extraByte) output.WriteByte(0);
            });
            using var pdf = PdfDocument.Open(WithPayload(carrier, encoded, "/Filter /FlateDecode").Pdf);
            var handle = pdf.ListAttachments().Single().Handle;
            if (extraByte)
            {
                ExpectPdf(PdfErrorCode.LimitExceeded, () => pdf.ReadAttachment(handle));
                byte[] armored = Encoding.ASCII.GetBytes(Convert.ToHexString(encoded) + ">");
                using var chained = PdfDocument.Open(WithPayload(carrier, armored, "/Filter [/AHx /Fl]").Pdf,
                    options: new PdfOpenOptions { MaximumParsedValues = 2_000_000 });
                var chainedHandle = chained.ListAttachments().Single().Handle;
                ExpectPdf(PdfErrorCode.LimitExceeded, () => chained.CopyAttachmentTo(chainedHandle, Stream.Null));
            }
            else
            {
                var result = pdf.ReadAttachment(handle);
                if (result.Length != limit || result.Span.IndexOfAnyExcept((byte)0) >= 0)
                    throw new InvalidDataException("Incorrect content at the decoded stream limit.");
            }
        }
    }

    private static void CheckStreamingChain(byte[] carrier, byte[] body)
    {
        byte[] deflated = Compress(stream => stream.Write(body));
        byte[] encoded = Encoding.ASCII.GetBytes(Convert.ToHexString(deflated) + ">");
        var (input, start) = WithPayload(carrier, encoded, "/Filter [/ASCIIHexDecode /FlateDecode]");
        using var cancellation = new CancellationTokenSource();
        using var source = new CancelDuringRead(input, start + encoded.Length / 2);
        using var pdf = PdfDocument.Open(source, leaveOpen: true);
        var handle = pdf.ListAttachments().Single().Handle;
        using var output = new MemoryStream();
        source.Cancel = cancellation;
        Expect<OperationCanceledException>(() => pdf.CopyAttachmentTo(handle, output, cancellation.Token));
        var prefix = output.ToArray();
        if (prefix.Length == 0 || prefix.Length >= body.Length || !prefix.AsSpan().SequenceEqual(body.AsSpan(0, prefix.Length)))
            throw new InvalidDataException("A chained copy must deliver a correct prefix before reading the rest of the payload.");
    }

    private static byte[] Compress(Action<Stream> write)
    {
        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            write(zlib);
        return buffer.ToArray();
    }

    private static (byte[] Pdf, int PayloadStart) WithPayload(byte[] carrier, byte[] encoded, string filters, int? length = null)
    {
        using var output = new MemoryStream();
        void Write(string s) => output.Write(Encoding.ASCII.GetBytes(s));
        string previous = Encoding.Latin1.GetString(carrier);
        int prev = int.Parse(previous[(previous.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0],
            CultureInfo.InvariantCulture);
        output.Write(carrier);
        Write($"6 0 obj\n<< /Type /EmbeddedFile /Length {length ?? encoded.Length} /Params << /Size 1 >> {filters} >>\nstream\n");
        int start = (int)output.Position;
        output.Write(encoded);
        Write("\nendstream\nendobj\n");
        long xref = output.Position;
        Write($"xref\n6 1\n{carrier.Length:D10} 00000 n \ntrailer\n<< /Size 7 /Root 1 0 R /Prev {prev} >>\nstartxref\n{xref}\n%%EOF\n");
        return (output.ToArray(), start);
    }

    private sealed class CancelDuringRead(byte[] data, int trigger) : MemoryStream(data)
    {
        public CancellationTokenSource? Cancel { get; set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            long start = Position;
            int read = base.Read(buffer, offset, count);
            if (start <= trigger && Position > trigger) Cancel?.Cancel();
            return read;
        }
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    private static void ExpectPdf(PdfErrorCode code, Action action)
    {
        try { action(); } catch (PdfException error) when (error.Code == code) { return; }
        throw new InvalidDataException($"Expected {code}.");
    }
}
