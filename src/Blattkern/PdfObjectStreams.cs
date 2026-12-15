namespace Blattkern;

internal static class PdfObjectStreams
{
    // One header and decoded stream are retained per operation. Revisiting an
    // evicted stream spends the same decode budget as its first visit.
    internal sealed record Container(long Offset, byte[] Bytes, int Length, int[] Numbers, int[] Starts);

    internal static PdfIndirect Read(PdfRef expected, int slot, PdfIndirect container, PdfSyntax syntax,
        Func<PdfRef, PdfIndirect> resolve)
    {
        if (expected.Generation != 0 || container.Reference.Generation != 0 || container.StreamOffset is not long offset ||
            container.Value is not PdfDictionary dictionary ||
            dictionary.Entries.GetValueOrDefault("Type") is not PdfName { Value: "ObjStm" })
            throw Malformed("Invalid object stream or compressed object generation.");

        var cached = syntax.CachedContainer;
        if (cached == null || cached.Offset != offset)
        {
            long count = PdfStreams.Integer(dictionary, "N", resolve);
            long first = PdfStreams.Integer(dictionary, "First", resolve);
            if (count < 1 || first < 1 || slot < 0 || slot >= count)
                throw Malformed("Invalid object stream header or index.");
            if (count > 250_000 || first > PdfStreams.MaxDecodedBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Object stream header exceeds the size limit.");
            using var decoded = new MemoryStream();
            PdfStreams.CopyDecoded(container, syntax, resolve, decoded);
            if (first >= decoded.Length || count * 4 - 1 > first)
                throw Malformed("Object stream header exceeds the decoded data.");

            byte[] data = decoded.GetBuffer();
            var header = syntax.DecodedSlice(data, 0, (int)first);
            int[] numbers = new int[(int)count];
            int[] starts = new int[numbers.Length];
            var seen = new HashSet<int>();
            for (int i = 0; i < numbers.Length; i++)
            {
                if ((i & 255) == 0) syntax.Cancellation.ThrowIfCancellationRequested();
                long number = header.ReadInteger();
                long relative = header.ReadInteger();
                if (number is <= 0 or > int.MaxValue || number == container.Reference.Number || !seen.Add((int)number))
                    throw Malformed("Invalid object number in object stream header.");
                if (relative < 0 || relative >= decoded.Length - first)
                    throw Malformed("Invalid relative object stream offset.");
                if (i == 0 && relative != 0)
                {
                    // Some producers count the header's final line ending in every relative offset.
                    using var gap = syntax.DecodedSlice(data, (int)first, (int)relative);
                    if (gap.SkipWhitespace(0) != relative)
                        throw Malformed("Unexpected data before first compressed object.");
                }
                numbers[i] = (int)number;
                starts[i] = (int)(first + relative);
                if (i > 0 && starts[i] <= starts[i - 1])
                    throw Malformed("Object stream offsets are out of order.");
                if (!PdfSyntax.IsTokenBoundary(data[starts[i] - 1], data[starts[i]]))
                    throw Malformed("Object stream offset splits a PDF token.");
            }
            if (!header.AtEnd()) throw Malformed("Unexpected data before first compressed object.");
            cached = new Container(offset, data, (int)decoded.Length, numbers, starts);
            syntax.CachedContainer = cached;
        }

        if (slot < 0 || slot >= cached.Numbers.Length || cached.Numbers[slot] != expected.Number)
            throw Malformed("Cross-reference index does not match the compressed object number.");
        int start = cached.Starts[slot];
        int end = slot + 1 == cached.Numbers.Length ? cached.Length : cached.Starts[slot + 1];
        var member = syntax.DecodedSlice(cached.Bytes, start, end - start);
        var value = member.ReadValue();
        if (value is PdfRef || !member.AtEnd())
            throw Malformed("Invalid compressed object value or trailing syntax.");
        return new PdfIndirect(expected, value, null) { IsCompressed = true };
    }

    private static PdfException Malformed(string message) => new(PdfErrorCode.MalformedPdf, message);
}
