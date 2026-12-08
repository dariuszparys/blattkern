namespace Blattkern;

internal static partial class PdfStreams
{
    // ISO 32000-1 §7.4.4.2. Each dictionary entry is an earlier phrase plus one byte.
    // Decode each phrase backwards into fixed scratch space. A phrase can span output reads.
    private sealed class LzwFilter : EmbeddedFilter
    {
        private const int Clear = 256, End = 257, FirstEntry = 258, TableSize = 4096;
        private readonly int earlyChange;
        private readonly ushort[] prefix = new ushort[TableSize];
        private readonly byte[] suffix = new byte[TableSize];
        private readonly byte[] phrase = new byte[TableSize];
        private int cursor = TableSize;
        private int width = 9, next = FirstEntry, previous = -1;
        private byte previousFirstByte;
        private int bits, pending;
        private bool started, ended;

        public LzwFilter(Stream input, PdfSyntax syntax, long earlyChange)
            : base(new BufferedStream(input, FilterChunkSize), syntax)
        {
            if (earlyChange is not (0 or 1)) throw Malformed("LZW EarlyChange must be 0 or 1.");
            this.earlyChange = (int)earlyChange;
        }

        protected override int DecodeChunk(Span<byte> buffer)
        {
            int written = 0;
            while (written < buffer.Length && !ended)
            {
                if (cursor == phrase.Length)
                {
                    ReadCode();
                    continue;
                }
                int count = Math.Min(phrase.Length - cursor, buffer.Length - written);
                phrase.AsSpan(cursor, count).CopyTo(buffer[written..]);
                written += count;
                cursor += count;
            }
            return written;
        }

        private void ReadCode()
        {
            while (bits < width)
            {
                int octet = Input.ReadByte();
                if (octet < 0) throw Malformed("LZW stream is missing its end code.");
                pending = (pending << 8) | octet;
                bits += 8;
            }
            bits -= width;
            int code = pending >> bits;
            pending &= (1 << bits) - 1;
            if (code == Clear)
            {
                started = true;
                next = FirstEntry;
                width = 9;
                previous = -1;
                return;
            }
            if (!started) throw Malformed("LZW stream must begin with a clear code.");
            if (code == End)
            {
                if (pending != 0 || Input.ReadByte() != -1) throw Malformed("Unexpected data after the LZW end code.");
                ended = true;
                return;
            }
            if (code > next || (code == next && previous < 0)) throw Malformed("Undefined LZW phrase code.");
            int word = code;
            if (code == next)
            {
                phrase[--cursor] = previousFirstByte;
                word = previous;
            }
            while (word >= FirstEntry)
            {
                phrase[--cursor] = suffix[word];
                word = prefix[word];
            }
            byte first = (byte)word;
            phrase[--cursor] = first;
            if (previous >= 0 && next < TableSize)
            {
                prefix[next] = (ushort)previous;
                suffix[next++] = first;
                if (width < 12 && next + earlyChange == 1 << width) width++;
            }
            previous = code;
            previousFirstByte = first;
        }
    }
}
