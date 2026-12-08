using System.Buffers;
using System.IO.Compression;

namespace Blattkern;

internal static partial class PdfStreams
{
    internal const int MaxDecodedBytes = 64 << 20;
    private readonly record struct Encoding(long Offset, long Length, bool Flate, bool Png, PdfEmptyPasswordReader? Security = null);

    internal static void CopyDecoded(PdfIndirect obj, PdfSyntax syntax, Func<PdfRef, PdfIndirect> resolve, Stream destination)
    {
        var encoding = Inspect(obj, syntax, resolve, 0);
        Decode(syntax, encoding, destination);
    }

    internal static ReadOnlyMemory<byte> ReadOwned(PdfIndirect obj, PdfSyntax syntax, Func<PdfRef, PdfIndirect> resolve)
    {
        var encoding = Inspect(obj, syntax, resolve, 0);
        return Decode(syntax, encoding, destination: null);
    }

    internal static byte[] ReadXref(PdfIndirect obj, PdfSyntax syntax, int recordWidth, int recordCount)
    {
        if (recordWidth <= 0 || recordCount < 0)
            throw Malformed("Invalid cross-reference record dimensions.");
        var encoding = Inspect(obj, syntax, null, recordWidth);
        long byteCount = ((long)recordWidth + (encoding.Png ? 1 : 0)) * recordCount;
        if (byteCount > MaxDecodedBytes)
            throw Limit("Cross-reference stream exceeds the decoded stream limit.");
        if (!encoding.Flate && encoding.Length != byteCount)
            throw Malformed("Cross-reference stream length disagrees with its record count.");
        syntax.CheckDecodedBudget(byteCount);
        var bytes = new byte[(int)byteCount];
        using var buffer = new MemoryStream(bytes, writable: true);
        Decode(syntax, encoding, buffer, bytes.Length);
        if (!encoding.Png) return bytes;

        var records = new byte[recordWidth * recordCount];
        for (int row = 0; row < recordCount; row++)
        {
            if ((row & 255) == 0) syntax.Cancellation.ThrowIfCancellationRequested();
            int position = row * recordWidth;
            int encoded = position + row;
            int tag = bytes[encoded++];
            if (tag > 4) throw Malformed("Invalid PNG predictor row tag.");
            for (int column = 0; column < recordWidth; column++, position++)
            {
                int left = column == 0 ? 0 : records[position - 1];
                int up = row == 0 ? 0 : records[position - recordWidth];
                int upperLeft = row == 0 || column == 0 ? 0 : records[position - recordWidth - 1];
                int prediction = tag switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upperLeft),
                    _ => 0
                };
                records[position] = unchecked((byte)(bytes[encoded++] + prediction));
            }
        }
        return records;
    }

    private static int Paeth(int left, int up, int corner)
    {
        int p = left + up - corner;
        int a = Math.Abs(p - left), b = Math.Abs(p - up), c = Math.Abs(p - corner);
        if (a <= b && a <= c) return left;
        return b <= c ? up : corner;
    }

    internal static long Integer(PdfDictionary dictionary, string key, Func<PdfRef, PdfIndirect>? resolve,
        long? defaultValue = null, bool requireUncompressed = false)
    {
        var value = Resolve(dictionary.Entries.GetValueOrDefault(key), resolve, requireUncompressed);
        if (value is PdfInteger number) return number.Value;
        if (value is null or PdfNull && defaultValue.HasValue) return defaultValue.Value;
        throw Malformed($"Invalid /{key} in a stream dictionary.");
    }

    private static PdfValue? Resolve(PdfValue? value, Func<PdfRef, PdfIndirect>? resolve, bool requireUncompressed = false)
    {
        if (value is not PdfRef reference) return value;
        if (resolve == null) throw Malformed("Indirect value in a cross-reference stream decoding parameter.");
        var obj = resolve(reference);
        if (obj.StreamOffset.HasValue || obj.Value is PdfRef || (requireUncompressed && obj.IsCompressed))
            throw Malformed("Invalid indirect stream parameter.");
        return obj.Value;
    }

    private static Encoding Inspect(PdfIndirect obj, PdfSyntax syntax, Func<PdfRef, PdfIndirect>? resolve, int xrefWidth)
    {
        if (obj.StreamOffset is not long offset || obj.Value is not PdfDictionary dictionary)
            throw Malformed("Expected a PDF stream object.");
        var entries = dictionary.Entries;
        if (entries.GetValueOrDefault("F") is not (null or PdfNull))
            throw Unsupported("External stream data is unsupported.");
        bool objectStream = entries.GetValueOrDefault("Type") is PdfName { Value: "ObjStm" };
        long length = Integer(dictionary, "Length", resolve, requireUncompressed: objectStream);
        syntax.VerifyStreamEnd(offset, length);

        var filter = Resolve(entries.GetValueOrDefault("Filter"), resolve);
        var parameters = Resolve(entries.GetValueOrDefault("DecodeParms"), resolve);
        if (filter is null or PdfNull or PdfArray { Items.Count: 0 })
        {
            if (parameters is not (null or PdfNull or PdfArray { Items.Count: 0 }))
                throw Malformed("Decode parameters supplied without a stream filter.");
            return new Encoding(offset, length, false, false, obj.Security);
        }
        if (filter is PdfArray filters)
        {
            if (filters.Items.Count != 1)
                throw Unsupported("Only a single FlateDecode filter is supported.");
            filter = Resolve(filters.Items[0], resolve);
            if (parameters is PdfArray parameterArray && parameterArray.Items.Count == 1)
                parameters = Resolve(parameterArray.Items[0], resolve);
            else if (parameters is not (null or PdfNull or PdfDictionary))
                throw Malformed("Expected one decode parameter for the filter array.");
        }
        if (filter is not PdfName) throw Malformed("Invalid PDF filter name.");
        if (filter is not PdfName { Value: "FlateDecode" })
            throw Unsupported("Unsupported PDF stream filter.");
        if (parameters is null or PdfNull)
            return new Encoding(offset, length, true, false, obj.Security);
        if (parameters is not PdfDictionary settings)
            throw Malformed("Invalid FlateDecode parameters.");
        long predictor = Integer(settings, "Predictor", resolve, 1);
        if (predictor == 1) return new Encoding(offset, length, true, false, obj.Security);
        if (xrefWidth == 0 || predictor is < 10 or > 15 ||
            Integer(settings, "Colors", resolve, 1) != 1 || Integer(settings, "BitsPerComponent", resolve, 8) != 8 ||
            Integer(settings, "Columns", resolve, 1) != xrefWidth)
            throw Unsupported("Unsupported FlateDecode predictor or row geometry.");
        return new Encoding(offset, length, true, true, obj.Security);
    }

    private static ReadOnlyMemory<byte> Decode(PdfSyntax syntax, Encoding encoding, Stream? destination, int? expectedBytes = null)
    {
        syntax.Cancellation.ThrowIfCancellationRequested();
        syntax.ChargeEncoded(encoding.Length);
        if (encoding.Security is { } security)
        {
            if (encoding.Length > MaxDecodedBytes)
                throw Limit("Encrypted stream exceeds the buffered stream limit.");
            byte[] plain = security.Decrypt(syntax.ReadSpan(encoding.Offset, (int)encoding.Length), syntax);
            if (encoding.Flate)
            {
                using var buffer = syntax.DecodedSlice(plain);
                return Inflate(buffer, new Encoding(0, plain.Length, true, false), destination, expectedBytes);
            }
            if (destination is null) return plain;
            destination.Write(plain);
            return default;
        }
        if (encoding.Flate) return Inflate(syntax, encoding, destination, expectedBytes);

        if (encoding.Length > MaxDecodedBytes) throw Limit("Stream exceeds the decoded size limit.");
        syntax.ChargeDecoded(encoding.Length);
        if (destination != null)
        {
            syntax.CopyBytesTo(encoding.Offset, encoding.Length, destination, syntax.Cancellation);
            return default;
        }

        // Inspect verified the unfiltered stream's physical boundaries. /Params/Size is only metadata.
        var owned = GC.AllocateUninitializedArray<byte>((int)encoding.Length);
        syntax.ReadBytes(encoding.Offset, owned.AsSpan());
        syntax.Cancellation.ThrowIfCancellationRequested();
        return owned;
    }

    private static ReadOnlyMemory<byte> Inflate(PdfSyntax syntax, Encoding encoding, Stream? destination, int? expectedBytes)
    {
        using var source = new FlateInput(syntax, encoding.Offset, encoding.Length);
        using var decoder = new ZLibStream(source, CompressionMode.Decompress);
        const int chunkSize = 8192;
        byte[] chunk = ArrayPool<byte>.Shared.Rent(chunkSize);
        byte[] owned = [];
        int total = 0;
        try
        {
            while (true)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                int count;
                try { count = decoder.Read(chunk.AsSpan(0, chunkSize)); }
                catch (InvalidDataException) { throw Malformed("Invalid FlateDecode data."); }
                if (count == 0) break;
                int next = total + count;
                if (next > MaxDecodedBytes) throw Limit("Stream exceeds the decoded size limit.");
                if (expectedBytes.HasValue && next > expectedBytes.Value)
                    throw Malformed("Excess cross-reference stream data.");
                syntax.ChargeDecoded(count);
                if (destination != null)
                    destination.Write(chunk.AsSpan(0, count));
                else
                {
                    if (next > owned.Length)
                        Array.Resize(ref owned, Math.Min(MaxDecodedBytes, Math.Max(next, owned.Length * 2)));
                    chunk.AsSpan(0, count).CopyTo(owned.AsSpan(total));
                }
                total = next;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
        if (source.Position != encoding.Length)
            throw Malformed("Unexpected bytes after the FlateDecode data.");
        if (expectedBytes.HasValue && total != expectedBytes.Value)
            throw Malformed("Truncated cross-reference stream records.");
        syntax.Cancellation.ThrowIfCancellationRequested();
        return destination == null ? owned.AsMemory(0, total) : default;
    }

    // An inflater requesting additional input after /Length has not seen a complete
    // zlib member. Reporting ordinary EOF here can hide a truncated checksum.
    private sealed class FlateInput(PdfSyntax syntax, long start, long length) : Stream
    {
        private long consumed;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return 0;
            if (consumed == length) throw Malformed("Truncated FlateDecode data.");
            // Return the final byte alone. This makes trailing data detectable even
            // when the inflater would otherwise read ahead past the zlib checksum.
            long remaining = length - consumed;
            int count = (int)Math.Min(buffer.Length, remaining > 1 ? remaining - 1 : 1);
            syntax.ReadBytes(start + consumed, buffer[..count]);
            consumed += count;
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => consumed; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static PdfException Malformed(string message) => new(PdfErrorCode.MalformedPdf, message);
    private static PdfException Unsupported(string message) => new(PdfErrorCode.UnsupportedFeature, message);
    private static PdfException Limit(string message) => new(PdfErrorCode.LimitExceeded, message);
}
