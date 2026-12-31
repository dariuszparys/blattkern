using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace Blattkern;

internal static partial class PdfStreams
{
    internal const int MaxDecodedBytes = 64 << 20;
    private readonly record struct Encoding(long Offset, long Length, bool Flate, bool Png, PdfObjectCipher? Security = null,
        bool AllowMissingChecksum = false);

    internal static void CopyDecoded(PdfIndirect obj, PdfSyntax syntax, Func<PdfRef, PdfIndirect> resolve, Stream destination,
        bool requireObjectStream = false)
    {
        var encoding = InspectStream(obj, syntax, resolve, out var filters, requireObjectStream);
        Decode(syntax, SingleFilterEncoding(encoding, filters, resolve, 0), destination);
    }

    internal static byte[] ReadXref(PdfIndirect obj, PdfSyntax syntax, int recordWidth, int recordCount)
    {
        if (recordWidth <= 0 || recordCount < 0)
            throw Malformed("Invalid cross-reference record dimensions.");
        var stream = InspectStream(obj, syntax, null, out var filters);
        var encoding = SingleFilterEncoding(stream, filters, null, recordWidth);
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

    private readonly record struct StreamFilters(PdfValue? Filter, PdfValue? Single, PdfValue? Parameters);

    private static Encoding InspectStream(PdfIndirect obj, PdfSyntax syntax, Func<PdfRef, PdfIndirect>? resolve,
        out StreamFilters filters, bool requireObjectStream = false)
    {
        if (obj.StreamOffset is not long offset || obj.Value is not PdfDictionary dictionary)
            throw Malformed("Expected a PDF stream object.");
        var entries = dictionary.Entries;
        if (entries.GetValueOrDefault("F") is not (null or PdfNull))
            throw Unsupported("External stream data is unsupported.");
        var type = entries.GetValueOrDefault("Type");
        if (requireObjectStream) type = Resolve(type, resolve, requireUncompressed: true);
        bool objectStream = type is PdfName { Value: "ObjStm" };
        if (requireObjectStream && !objectStream) throw Malformed("Invalid object stream type.");
        long length = Integer(dictionary, "Length", resolve, requireUncompressed: objectStream);
        syntax.VerifyStreamEnd(offset, length);

        var filter = Resolve(entries.GetValueOrDefault("Filter"), resolve);
        var single = filter is PdfArray { Items: [var entry] } ? Resolve(entry, resolve) : filter;
        filters = new(filter, single, Resolve(entries.GetValueOrDefault("DecodeParms"), resolve));
        return new Encoding(offset, length, false, false, obj.Security);
    }

    private static Encoding SingleFilterEncoding(Encoding encoding, StreamFilters filters,
        Func<PdfRef, PdfIndirect>? resolve, int xrefWidth, bool embedded = false)
    {
        var parameters = filters.Parameters;
        if (filters.Filter is null or PdfNull or PdfArray { Items.Count: 0 })
        {
            if (parameters is not (null or PdfNull or PdfArray { Items.Count: 0 }))
                throw Malformed("Decode parameters supplied without a stream filter.");
            return encoding;
        }
        if (filters.Filter is PdfArray { Items.Count: not 1 })
            throw Unsupported("Only a single FlateDecode filter is supported.");
        if (filters.Filter is PdfArray || embedded)
        {
            if (parameters is PdfArray { Items: [var value] })
                parameters = Resolve(value, resolve);
            else if (parameters is not (null or PdfNull or PdfDictionary))
                throw Malformed("Expected one decode parameter for the filter.");
        }
        if (filters.Single is not PdfName name) throw Malformed("Invalid PDF filter name.");
        if (name.Value != "FlateDecode" && !(embedded && name.Value == "Fl"))
            throw Unsupported("Unsupported PDF stream filter.");
        if (parameters is null or PdfNull) return encoding with { Flate = true };
        if (parameters is not PdfDictionary settings)
            throw Malformed("Invalid FlateDecode parameters.");
        long predictor = Integer(settings, "Predictor", resolve, 1);
        if (predictor == 1) return encoding with { Flate = true };
        if (xrefWidth == 0 || predictor is < 10 or > 15 ||
            Integer(settings, "Colors", resolve, 1) != 1 || Integer(settings, "BitsPerComponent", resolve, 8) != 8 ||
            Integer(settings, "Columns", resolve, 1) != xrefWidth)
            throw Unsupported("Unsupported FlateDecode predictor or row geometry.");
        return encoding with { Flate = true, Png = true };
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
                return Inflate(buffer, encoding with { Offset = 0, Length = plain.Length }, destination, expectedBytes);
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

    // FlateDecode has no preset dictionary. The runtime reports a zlib header that asks for one through
    // an exception type that is not public, so the input streams reject the flag before zlib sees it.
    private static void RejectPresetDictionary(ReadOnlySpan<byte> delivered, long position)
    {
        if (position <= 1 && position + delivered.Length > 1 && (delivered[(int)(1 - position)] & 0x20) != 0)
            throw Malformed("FlateDecode data requests a preset dictionary.");
    }

    private static ReadOnlyMemory<byte> Inflate(PdfSyntax syntax, Encoding encoding, Stream? destination, int? expectedBytes)
    {
        var checksum = encoding.AllowMissingChecksum ? new MissingChecksum() : null;
        using var source = new FlateInput(syntax, encoding.Offset, encoding.Length, checksum);
        var result = Inflate(syntax, source, destination, expectedBytes, checksum);
        if (source.Position != encoding.Length)
            throw Malformed("Unexpected bytes after the FlateDecode data.");
        return result;
    }

    private static ReadOnlyMemory<byte> Inflate(PdfSyntax syntax, Stream source, Stream? destination, int? expectedBytes,
        MissingChecksum? checksum = null)
    {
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
                int count = InflateChunk(decoder, chunk.AsSpan(0, chunkSize), checksum);
                if (count == 0) break;
                int next = total + count;
                if (next > MaxDecodedBytes) throw Limit("Stream exceeds the decoded size limit.");
                if (expectedBytes.HasValue && next > expectedBytes.Value)
                    throw Malformed("Excess cross-reference stream data.");
                syntax.ChargeDecoded(count);
                if (destination != null)
                    destination.Write(chunk.AsSpan(0, count));
                else
                    AppendOwned(ref owned, total, chunk.AsSpan(0, count));
                total = next;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
        if (expectedBytes.HasValue && total != expectedBytes.Value)
            throw Malformed("Truncated cross-reference stream records.");
        syntax.Cancellation.ThrowIfCancellationRequested();
        return destination == null ? owned.AsMemory(0, total) : default;
    }

    internal static int InlineFlateEnd(ReadOnlyMemory<byte> data, PdfSyntax syntax)
    {
        using var source = new InlineFlateInput(data, syntax);
        Inflate(syntax, source, Stream.Null, null);
        return source.EndMarker;
    }

    // ZLibStream can read ahead past the checksum. Feed it up to each possible
    // separator, never through it. If the decoder needs more, that EI was part of
    // the image. Each byte is fed at most once, including any false markers.
    private sealed class InlineFlateInput(ReadOnlyMemory<byte> data, PdfSyntax syntax) : DecoderInput
    {
        private int position, separator, nonSpaceEnd;

        public int EndMarker => position >= nonSpaceEnd ? separator + 1 :
            throw Malformed("Unexpected bytes after inline FlateDecode data.");

        public override int Read(Span<byte> buffer)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return 0;
            var bytes = data.Span;
            if (position == separator)
            {
                int marker = PdfContentScanner.FindImageMarker(bytes, position + 2, syntax.Cancellation);
                if (marker < 0) throw Malformed("Missing inline FlateDecode image terminator.");
                separator = marker - 1;
                nonSpaceEnd = separator;
                while (nonSpaceEnd > position && PdfSyntax.IsWhitespace(bytes[nonSpaceEnd - 1]))
                {
                    if ((nonSpaceEnd & 8191) == 0) syntax.Cancellation.ThrowIfCancellationRequested();
                    nonSpaceEnd--;
                }
            }
            // Deliver the last non-space byte separately. This exposes trailing junk
            // and allows both whitespace in the checksum and a multi-byte separator.
            int remaining = position < nonSpaceEnd ? nonSpaceEnd - position : separator - position;
            int count = Math.Min(buffer.Length, remaining > 1 ? remaining - 1 : 1);
            syntax.ChargeEncoded(count);
            var chunk = bytes.Slice(position, count);
            RejectPresetDictionary(chunk, position);
            chunk.CopyTo(buffer);
            position += count;
            return count;
        }
    }

    private static void AppendOwned(ref byte[] owned, int offset, ReadOnlySpan<byte> chunk)
    {
        int next = offset + chunk.Length;
        if (next > owned.Length)
            Array.Resize(ref owned, Math.Min(MaxDecodedBytes, Math.Max(next, owned.Length * 2)));
        chunk.CopyTo(owned.AsSpan(offset));
    }

    private static int InflateChunk(ZLibStream decoder, Span<byte> buffer, MissingChecksum? checksum)
    {
        int count;
        try { count = decoder.Read(buffer); }
        catch (InvalidDataException) { throw Malformed(checksum is { Supplied: true } ? Truncated : "Invalid FlateDecode data."); }
        checksum?.Add(buffer[..count]);
        return count;
    }

    private const string Truncated = "Truncated FlateDecode data.";

    // Some producers end an attachment after the last DEFLATE block and leave out the Adler-32 of RFC 1950.
    // Every output byte has been delivered when the inflater asks for input past the end, so the checksum of that
    // output completes the zlib member. The final block needs at least one bit more if the data is cut off. The
    // supplied bytes then cannot also hold the whole checksum, and anything they decode to is refused.
    private sealed class MissingChecksum
    {
        private uint checksum = 1;
        private int supplied;

        public bool Supplied => supplied != 0;

        public void Add(ReadOnlySpan<byte> output)
        {
            if (Supplied && !output.IsEmpty) throw Malformed(Truncated);
            checksum = PdfFlate.Adler32(checksum, output);
        }

        public int Supply(Span<byte> buffer)
        {
            Span<byte> bytes = stackalloc byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, checksum);
            int count = Math.Min(buffer.Length, bytes.Length - supplied);
            if (count == 0) throw Malformed(Truncated);
            bytes.Slice(supplied, count).CopyTo(buffer);
            supplied += count;
            return count;
        }
    }

    // An inflater requesting additional input after /Length has not seen a complete
    // zlib member. Reporting ordinary EOF here can hide a truncated checksum.
    private sealed class FlateInput(PdfSyntax syntax, long start, long length, MissingChecksum? checksum) : Stream
    {
        private long consumed;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return 0;
            if (consumed == length) return checksum?.Supply(buffer) ?? throw Malformed(Truncated);
            // Return the final byte alone. This makes trailing data detectable even
            // when the inflater would otherwise read ahead past the zlib checksum.
            long remaining = length - consumed;
            int count = (int)Math.Min(buffer.Length, remaining > 1 ? remaining - 1 : 1);
            syntax.ReadBytes(start + consumed, buffer[..count]);
            RejectPresetDictionary(buffer[..count], consumed);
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
