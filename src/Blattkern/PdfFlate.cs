using System.Buffers;
using System.Buffers.Binary;

namespace Blattkern;

// Produce the same zlib stream on every host, independent of the platform compressor.
// One final DEFLATE block with fixed Huffman codes (RFC 1950 and RFC 1951 §3.2).
internal static class PdfFlate
{
    private const int Window = 32768;
    private const int BucketBits = 14;
    private const int Buckets = 1 << BucketBits;
    private const int MinMatch = sizeof(uint); // Index four-byte prefixes.
    private const int MaxMatch = 258;
    private const int MaxProbes = 16;

    // The caller supplies one input-sized buffer. Stop early if a token and the
    // trailer might not fit. At that point the PDF filter entry already costs more.
    internal static int Encode(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (output.Length < 12) return 0;
        int[] scratch = ArrayPool<int>.Shared.Rent(Buckets + Math.Min(input.Length, Window));
        try
        {
            Span<int> heads = scratch.AsSpan(0, Buckets);
            Span<int> previous = scratch.AsSpan(Buckets);
            heads.Fill(-1);
            output[0] = 0x78; // DEFLATE, 32 KiB window
            output[1] = 0x01; // No preset dictionary
            var bits = new BitWriter(output[2..]);
            bits.Write(3, 3); // BFINAL=1, BTYPE=01

            int position = 0;
            while (position < input.Length)
            {
                // At most 31 bits per match, 7 for end-of-block, one partial byte and 4 for Adler-32.
                if (bits.Count + 12 > output.Length) return 0;
                int length = MinMatch - 1, distance = 0;
                if (position + MinMatch <= input.Length)
                {
                    var prefix = input.Slice(position, Math.Min(input.Length - position, MaxMatch));
                    int oldest = Math.Max(0, position - Window);
                    int candidate = heads[Hash(input, position)];
                    // Search newest first, keeping the nearest match on ties.
                    for (int i = 0; i < MaxProbes && candidate >= oldest; i++, candidate = previous[candidate % Window])
                    {
                        if (prefix[length] != input[candidate + length]) continue;
                        int matched = prefix.CommonPrefixLength(input[candidate..]);
                        if (matched > length)
                        {
                            length = matched;
                            distance = position - candidate;
                            if (length == prefix.Length) break;
                        }
                    }
                }

                if (distance == 0)
                {
                    bits.Symbol(input[position]);
                    length = 1;
                }
                else bits.Match(length, distance);

                // Insert even the positions skipped by a match. Every reachable
                // link in the ring belongs to this stream and is still in the window.
                int end = position + length;
                for (; position < end; position++)
                {
                    if (position + MinMatch > input.Length) continue;
                    int hash = Hash(input, position);
                    previous[position % Window] = heads[hash];
                    heads[hash] = position;
                }
            }

            bits.Symbol(256);
            bits.Write(0, 7); // Flush any partial byte with zero padding.
            BinaryPrimitives.WriteUInt32BigEndian(output[(2 + bits.Count)..], Adler32(1, input));
            return 2 + bits.Count + 4;
        }
        finally { ArrayPool<int>.Shared.Return(scratch, clearArray: true); }
    }

    private static int Hash(ReadOnlySpan<byte> data, int i)
    {
        uint key = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]);
        return (int)(unchecked(key * 2654435761u) >> (32 - BucketBits));
    }

    /// <summary>Continues an Adler-32 checksum. Pass 1 for the first bytes.</summary>
    internal static uint Adler32(uint checksum, ReadOnlySpan<byte> input)
    {
        uint a = checksum & 0xffff, b = checksum >> 16;
        while (!input.IsEmpty)
        {
            int count = Math.Min(5552, input.Length); // RFC 1950 §8.2, no overflow before reduction.
            foreach (byte value in input[..count])
            {
                a += value;
                b += a;
            }
            a %= 65521;
            b %= 65521;
            input = input[count..];
        }
        return b << 16 | a;
    }

    // DEFLATE packs bits low first, except for Huffman codes, which are reversed here once.
    private static readonly (int Value, int Width)[] Codes = FixedCodes();

    private static (int, int)[] FixedCodes()
    {
        var codes = new (int, int)[288 + 32];
        void Range(int start, int end, int first, int width)
        {
            for (int i = start; i <= end; i++)
            {
                int value = first + i - start, reversed = 0;
                for (int bit = 0; bit < width; bit++)
                    reversed = (reversed << 1) | ((value >> bit) & 1);
                codes[i] = (reversed, width);
            }
        }
        Range(0, 143, 0x30, 8);
        Range(144, 255, 0x190, 9);
        Range(256, 279, 0, 7);
        Range(280, 287, 0xc0, 8);
        Range(288, 319, 0, 5); // Distance alphabet
        return codes;
    }

    private ref struct BitWriter(Span<byte> destination)
    {
        private readonly Span<byte> output = destination;
        private int pending;
        private int used;
        internal int Count { get; private set; }

        internal void Write(int value, int width)
        {
            pending |= value << used;
            used += width;
            while (used >= 8)
            {
                output[Count++] = unchecked((byte)pending);
                pending >>= 8;
                used -= 8;
            }
        }

        internal void Symbol(int index)
        {
            var code = Codes[index];
            Write(code.Value, code.Width);
        }

        internal void Match(int length, int distance)
        {
            // RFC 1951 §3.2.5. After the initial exact codes, four successive length
            // codes share each extra-bit width, and two distance codes share each width.
            int n = length - 3;
            if (length == MaxMatch) Symbol(285);
            else if (n < 8) Symbol(257 + n);
            else
            {
                int extra = int.Log2(n) - 2;
                Symbol(257 + 4 * extra + (n >> extra));
                Write(n & ((1 << extra) - 1), extra);
            }

            int d = distance - 1;
            if (d < 4) Symbol(288 + d);
            else
            {
                int extra = int.Log2(d) - 1;
                Symbol(288 + 2 * extra + (d >> extra));
                Write(d & ((1 << extra) - 1), extra);
            }
        }
    }
}
