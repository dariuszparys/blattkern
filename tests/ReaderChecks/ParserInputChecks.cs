using System.Buffers;
using Blattkern;

internal static class ParserInputChecks
{
    internal static void Run(string fixtures)
    {
        byte[] expected = File.ReadAllBytes(Path.Combine(fixtures, "factur-x.xml"));
        byte[] compressed = File.ReadAllBytes(Path.Combine(fixtures, "reader", "object-stream.pdf"));
        var backing = new byte[compressed.Length + 63];
        compressed.CopyTo(backing, 29);
        using var manager = new SpanOnlyMemory(backing);
        CheckSlice(backing.AsMemory(29, compressed.Length), expected);
        CheckSlice(manager.Memory.Slice(29, compressed.Length), expected);

        using var shortReads = new ShortReadStream(compressed);
        using var streamPdf = PdfDocument.Open(shortReads, leaveOpen: true);
        CheckPayload(streamPdf, streamPdf.ListAttachments().Single().Handle, expected);

        byte[] content = new byte[192 * 1024];
        for (int i = 0; i < content.Length; i++) content[i] = (byte)i;
        using var carrier = PdfDocument.Open(Path.Combine(fixtures, "classic-invoice.pdf"));
        using var payload = new MemoryStream(content);
        using var updated = new MemoryStream();
        carrier.WriteWithAttachment(new PdfAttachmentRequest("large.bin", "application/octet-stream", payload, payload.Length), updated);
        using var borrowed = PdfDocument.Open(updated.GetBuffer().AsMemory(0, (int)updated.Length));
        CheckCancellation(borrowed, content);
        updated.Position = 0;
        using var seekable = PdfDocument.Open(updated, leaveOpen: true);
        CheckCancellation(seekable, content);
    }

    private static void CheckSlice(ReadOnlyMemory<byte> input, byte[] expected)
    {
        using var pdf = PdfDocument.Open(input);
        CheckPayload(pdf, pdf.ListAttachments().Single().Handle, expected);
        try
        {
            using var invalid = PdfDocument.Open(input[..^64]);
            throw new InvalidDataException("A truncated slice read beyond its logical end.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf) { }
    }

    private static void CheckCancellation(PdfDocument pdf, byte[] content)
    {
        var files = pdf.ListAttachments();
        var original = files.Single(f => f.DisplayName == "factur-x.xml");
        var large = files.Single(f => f.DisplayName == "large.bin");
        using var reentrant = new CallbackSink(() => pdf.CopyAttachmentTo(original.Handle, Stream.Null));
        pdf.CopyAttachmentTo(large.Handle, reentrant);
        if (!reentrant.GetBuffer().AsSpan(0, (int)reentrant.Length).SequenceEqual(content))
            throw new InvalidDataException("A nested extraction disturbed the outer parser.");

        using var stop = new CancellationTokenSource();
        using var sink = new CallbackSink(stop.Cancel);
        try
        {
            pdf.CopyAttachmentTo(large.Handle, sink, stop.Token);
            throw new InvalidDataException("Cancellation during extraction was ignored.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        if (sink.Length <= 0 || sink.Length >= content.Length)
            throw new InvalidDataException("The whole attachment was written before observing cancellation.");
        CheckPayload(pdf, large.Handle, content);
    }

    private static void CheckPayload(PdfDocument pdf, PdfAttachmentHandle handle, byte[] expected)
    {
        using var output = new MemoryStream();
        pdf.CopyAttachmentTo(handle, output);
        if (!output.ToArray().AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("Attachment differs across parser input types.");
    }

    private sealed class SpanOnlyMemory(byte[] bytes) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => bytes;
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    private sealed class ShortReadStream(byte[] input) : MemoryStream(input)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(3, count));
    }

    private sealed class CallbackSink(Action onWrite) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(buffer);
            onWrite();
        }
    }
}
