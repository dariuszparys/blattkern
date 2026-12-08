namespace Blattkern;

internal static partial class PdfStreams
{
    // ISO 32000-1 §7.4.4.2. Each dictionary entry is an earlier phrase plus one byte.
    // Decode a phrase backwards into fixed scratch space, so dictionary size bounds the work
    // before each output-budget check, including the code for the entry currently being built.
    private static ReadOnlyMemory<byte> DecodeLzw(ReadOnlySpan<byte> input, long earlyChange, PdfSyntax syntax)
    {
        if (earlyChange is not (0 or 1)) throw Malformed("LZW EarlyChange must be 0 or 1.");
        const int clear = 256, end = 257, firstEntry = 258, tableSize = 4096;
        var prefix = new ushort[tableSize];
        var suffix = new byte[tableSize];
        var phrase = new byte[tableSize];
        using var output = new MemoryStream();
        int width = 9, next = firstEntry, previous = -1;
        byte previousFirstByte = 0;
        int offset = 0, bits = 0, pending = 0;
        bool started = false;
        while (true)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            while (bits < width)
            {
                if (offset >= input.Length) throw Malformed("LZW stream is missing its end code.");
                pending = (pending << 8) | input[offset++];
                bits += 8;
            }
            bits -= width;
            int code = pending >> bits;
            pending &= (1 << bits) - 1;
            if (code == clear)
            {
                started = true;
                next = firstEntry;
                width = 9;
                previous = -1;
                continue;
            }
            if (!started) throw Malformed("LZW stream must begin with a clear code.");
            if (code == end)
            {
                if (pending != 0 || offset != input.Length) throw Malformed("Unexpected data after the LZW end code.");
                return output.GetBuffer().AsMemory(0, (int)output.Length);
            }
            if (code > next || (code == next && previous < 0)) throw Malformed("Undefined LZW phrase code.");
            int cursor = phrase.Length;
            int word = code;
            if (code == next)
            {
                phrase[--cursor] = previousFirstByte;
                word = previous;
            }
            while (word >= firstEntry)
            {
                phrase[--cursor] = suffix[word];
                word = prefix[word];
            }
            byte first = (byte)word;
            phrase[--cursor] = first;
            int length = phrase.Length - cursor;
            if (length > MaxDecodedBytes - output.Length) throw Limit("LZW stream exceeds the decoded size limit.");
            syntax.ChargeDecoded(length);
            output.Write(phrase.AsSpan(cursor));
            if (previous >= 0 && next < tableSize)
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
