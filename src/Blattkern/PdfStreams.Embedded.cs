using System.Buffers;
using System.IO.Compression;

namespace Blattkern;

internal static partial class PdfStreams
{
    internal static ReadOnlyMemory<byte> DecodeEmbedded(PdfIndirect obj, PdfSyntax syntax,
        Func<PdfRef, PdfIndirect> resolve, Stream? destination = null, bool allowMissingChecksum = false)
    {
        var encoding = InspectStream(obj, syntax, resolve, out var spec);
        if (spec.Filter is null or PdfNull or PdfArray { Items.Count: 0 } ||
            spec.Single is PdfName { Value: "FlateDecode" or "Fl" })
            return Decode(syntax, SingleFilterEncoding(encoding, spec, resolve, 0, embedded: true) with
                { AllowMissingChecksum = allowMissingChecksum }, destination);

        IReadOnlyList<PdfValue> filters = spec.Filter is PdfArray array ? array.Items : [spec.Filter];
        if (filters.Count > 8) throw Limit("Embedded stream filter chain is too long.");
        if (filters.Count > 1 && spec.Parameters is not (null or PdfNull or PdfArray))
            throw Malformed("Expected an array of decode parameters for multiple filters.");
        if (spec.Parameters is PdfArray parameterArray && parameterArray.Items.Count != filters.Count)
            throw Malformed("Decode parameters do not match the filter count.");

        long length = encoding.Length;
        if (length > MaxDecodedBytes) throw Limit("Encoded attachment exceeds the filter-chain size limit.");
        syntax.ChargeEncoded(length);
        if (obj.Security is not null && filters.Any(item => Resolve(item, resolve) is PdfName { Value: "Crypt" }))
            throw Unsupported("Explicit per-stream crypt filters are unsupported.");

        // Check AES-CBC padding on the complete encrypted stream before filtering.
        using var decrypted = obj.Security is { } security
            ? syntax.DecodedSlice(security.Decrypt(syntax.ReadSpan(encoding.Offset, (int)length), syntax))
            : null;
        Stream source = decrypted is null ? new EncodedInput(syntax, encoding.Offset, length) : new EncodedInput(decrypted, 0, decrypted.Length);
        try
        {
            for (int i = 0; i < filters.Count; i++)
            {
                var settings = spec.Parameters is PdfArray values ? Resolve(values.Items[i], resolve) : spec.Parameters;
                if (settings is not (null or PdfNull) && !(settings is PdfDictionary dict && Integer(dict, "Predictor", resolve, 1) == 1))
                    throw Unsupported("Unsupported embedded file decode parameters.");
                var entry = filters.Count == 1 ? spec.Single : Resolve(filters[i], resolve);
                if (entry is not PdfName name) throw Malformed("Expected a PDF filter name.");
                source = name.Value switch
                {
                    "FlateDecode" or "Fl" => new FlateFilter(source, syntax, allowMissingChecksum),
                    "LZWDecode" or "LZW" => new LzwFilter(source, syntax,
                        settings is PdfDictionary options ? Integer(options, "EarlyChange", resolve, 1) : 1),
                    "ASCIIHexDecode" or "AHx" => new AsciiFilter(source, syntax, hex: true),
                    "ASCII85Decode" or "A85" => new AsciiFilter(source, syntax, hex: false),
                    _ => throw Unsupported($"Unsupported embedded file filter /{name.Value}.")
                };
            }

            var result = CopyFilterOutput(source, destination);
            syntax.Cancellation.ThrowIfCancellationRequested();
            return result;
        }
        finally { source.Dispose(); }
    }

    private const int FilterChunkSize = 8192;

    private static ReadOnlyMemory<byte> CopyFilterOutput(Stream source, Stream? destination)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(FilterChunkSize);
        byte[] owned = [];
        int total = 0;
        try
        {
            int count;
            while ((count = source.Read(chunk, 0, FilterChunkSize)) != 0)
            {
                if (destination is null) AppendOwned(ref owned, total, chunk.AsSpan(0, count));
                else destination.Write(chunk, 0, count);
                total += count;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(chunk, clearArray: true); }
        return destination is null ? owned.AsMemory(0, total) : default;
    }

    private abstract class DecoderInput : Stream
    {
        public sealed override bool CanRead => true;
        public sealed override bool CanSeek => false;
        public sealed override bool CanWrite => false;
        public sealed override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public abstract override int Read(Span<byte> buffer);
        public sealed override void Flush() { }
        public sealed override long Length => throw new NotSupportedException();
        public sealed override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public sealed override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public sealed override void SetLength(long value) => throw new NotSupportedException();
        public sealed override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class EncodedInput(PdfSyntax syntax, long start, long length) : DecoderInput
    {
        private long consumed;
        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Min(buffer.Length, length - consumed);
            syntax.ReadBytes(start + consumed, buffer[..count]);
            consumed += count;
            return count;
        }
    }

    // Every filter owns its upstream and charges its own output, including intermediate stages.
    private abstract class EmbeddedFilter(Stream input, PdfSyntax syntax) : DecoderInput
    {
        protected Stream Input { get; } = input;
        private int total;

        public sealed override int Read(Span<byte> buffer)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return 0;
            int count = DecodeChunk(buffer[..Math.Min(buffer.Length, FilterChunkSize)]);
            if (count > MaxDecodedBytes - total) throw Limit("Stream exceeds the decoded size limit.");
            syntax.ChargeDecoded(count);
            total += count;
            return count;
        }

        protected abstract int DecodeChunk(Span<byte> buffer);

        protected override void Dispose(bool disposing)
        {
            if (disposing) Input.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class AsciiFilter(Stream input, PdfSyntax syntax, bool hex)
        : EmbeddedFilter(new BufferedStream(input, FilterChunkSize), syntax)
    {
        private ulong group;
        private int remaining;
        private bool ended;

        protected override int DecodeChunk(Span<byte> buffer)
        {
            int written = 0;
            while (written < buffer.Length)
            {
                if (remaining == 0 && (ended || !ReadGroup())) break;
                buffer[written++] = (byte)(group >> (8 * --remaining));
            }
            return written;
        }

        private bool ReadGroup()
        {
            group = 0;
            int digits = 0;
            while (true)
            {
                int c = Input.ReadByte();
                if (c < 0) throw Malformed(hex ? "Missing ASCIIHex end marker." : "Missing ASCII85 end marker.");
                if (c is 0 or 9 or 10 or 12 or 13 or 32) continue;
                if ((hex && c == '>') || (!hex && c == '~' && Input.ReadByte() == '>'))
                {
                    ended = true;
                    // Bytes after an ASCII terminator do not contribute to its output, but the
                    // preceding filters must still finish and validate their complete input.
                    CopyFilterOutput(Input, Stream.Null);
                    if (hex && digits == 1) { group *= 16; remaining = 1; }
                    if (!hex && digits > 0)
                    {
                        if (digits == 1) throw Malformed("Incomplete ASCII85 group.");
                        remaining = digits - 1;
                        for (; digits < 5; digits++) group = group * 85 + 84;
                        if (group > uint.MaxValue) throw Malformed("ASCII85 group exceeds 32 bits.");
                        group >>= 8 * (4 - remaining);
                    }
                    return remaining != 0;
                }
                if (hex)
                {
                    int digit = c switch { >= '0' and <= '9' => c - '0', >= 'a' and <= 'f' => c - 'a' + 10,
                        >= 'A' and <= 'F' => c - 'A' + 10, _ => throw Malformed("Invalid ASCIIHex digit.") };
                    group = group * 16 + (uint)digit;
                    if (++digits == 2) { remaining = 1; return true; }
                }
                else
                {
                    if (c == 'z' && digits == 0) { remaining = 4; return true; }
                    if (c is < '!' or > 'u') throw Malformed("Invalid ASCII85 digit.");
                    group = group * 85 + (uint)(c - '!');
                    if (++digits == 5)
                    {
                        if (group > uint.MaxValue) throw Malformed("ASCII85 group exceeds 32 bits.");
                        remaining = 4;
                        return true;
                    }
                }
            }
        }
    }

    private sealed class FlateFilter : EmbeddedFilter
    {
        private readonly MissingChecksum? checksum;
        private readonly StrictZlibInput compressed;
        private ZLibStream? inflater;
        private bool ended;

        public FlateFilter(Stream input, PdfSyntax syntax, bool allowMissingChecksum) : base(input, syntax)
        {
            checksum = allowMissingChecksum ? new MissingChecksum() : null;
            compressed = new StrictZlibInput(input, checksum);
        }

        protected override int DecodeChunk(Span<byte> buffer)
        {
            if (ended) return 0;
            inflater ??= new ZLibStream(compressed, CompressionMode.Decompress);
            int count = InflateChunk(inflater, buffer, checksum);
            if (count == 0)
            {
                if (compressed.HasData()) throw Malformed("Unexpected bytes after the FlateDecode data.");
                ended = true;
            }
            return count;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inflater?.Dispose();
            base.Dispose(disposing);
        }
    }

    // A previous filter's output length is unknown. Withhold the final byte of each input
    // chunk for a separate read so the inflater cannot silently consume trailing bytes.
    private sealed class StrictZlibInput(Stream input, MissingChecksum? checksum) : DecoderInput
    {
        private readonly byte[] chunk = new byte[FilterChunkSize];
        private int offset, length;
        private long delivered;
        public bool HasData()
        {
            if (offset < length) return true;
            offset = 0;
            length = input.Read(chunk.AsSpan());
            return length != 0;
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            if (!HasData()) return checksum?.Supply(buffer) ?? throw Malformed(Truncated);
            int remaining = length - offset;
            int count = Math.Min(remaining > 1 ? remaining - 1 : 1, buffer.Length);
            chunk.AsSpan(offset, count).CopyTo(buffer);
            RejectPresetDictionary(buffer[..count], delivered);
            delivered += count;
            offset += count;
            return count;
        }
    }
}
