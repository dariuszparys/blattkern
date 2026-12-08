namespace Blattkern;

/// <summary>Tokenizes a decoded content stream. Strings, arrays and dictionaries are complete operands.</summary>
internal static class PdfContentScanner
{
    internal static void Scan(ReadOnlyMemory<byte> bytes, Action<string, IReadOnlyList<PdfValue>> operation, PdfSyntax syntax)
    {
        using var tokens = syntax.DecodedSlice(bytes);
        var operands = new List<PdfValue>();
        while (!tokens.AtEnd())
        {
            long start = tokens.Position;
            string token = tokens.ReadToken();
            if (token[0] is '/' or '(' or '<' or '[' or '+' or '-' or '.' or >= '0' and <= '9' ||
                token is "true" or "false" or "null")
            {
                if (operands.Count >= PdfSyntax.MaxValueCount)
                    throw new PdfException(PdfErrorCode.LimitExceeded, "Too many content stream operands.");
                tokens.Position = start;
                operands.Add(tokens.ReadValue());
                continue;
            }

            tokens.ChargeWorkItem();
            operation(token, operands);
            if (token == "ID")
            {
                int end = InlineImageEnd(bytes.Span, checked((int)tokens.Position), operands, syntax.Cancellation);
                tokens.Position = end;
                tokens.RequireKeyword("EI");
                operands.Clear();
                operation("EI", operands);
            }
            operands.Clear();
        }
    }

    private static int InlineImageEnd(ReadOnlySpan<byte> bytes, int start, IReadOnlyList<PdfValue> entries,
        CancellationToken cancellation)
    {
        if (start >= bytes.Length || !IsSpace(bytes[start])) throw MalformedInlineImage();
        if (bytes[start++] == '\r' && start < bytes.Length && bytes[start] == '\n') start++;
        // For unfiltered images the geometry determines the end, even if the pixels contain " EI ".
        var fields = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < entries.Count; i += 2)
            if (entries[i] is PdfName key) fields[key.Value] = entries[i + 1];
        PdfValue? Field(string shortName, string longName) =>
            fields.GetValueOrDefault(shortName) ?? fields.GetValueOrDefault(longName);
        var filters = Field("F", "Filter");
        var firstFilter = filters is PdfArray { Items.Count: > 0 } chain ? chain.Items[0] : filters;
        // The two ASCII transports have unambiguous end markers, including when wrapping other filters.
        if (firstFilter is PdfName { Value: "ASCIIHexDecode" or "AHx" or "ASCII85Decode" or "A85" } transport)
        {
            bool hex = transport.Value is "ASCIIHexDecode" or "AHx";
            for (int i = start; i < bytes.Length; i++)
            {
                if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
                if (bytes[i] == '>' && (hex || (i > start && bytes[i - 1] == '~'))) return i + 1;
            }
            throw MalformedInlineImage();
        }
        if (filters is null &&
            Field("W", "Width") is PdfInteger { Value: > 0 and <= int.MaxValue } width &&
            Field("H", "Height") is PdfInteger { Value: > 0 and <= int.MaxValue } height)
        {
            bool mask = Field("IM", "ImageMask") is PdfBoolean { Value: true };
            long bits = mask ? 1 : (Field("BPC", "BitsPerComponent") as PdfInteger)?.Value ?? 0;
            int channels = mask ? 1 : (Field("CS", "ColorSpace") as PdfName)?.Value switch
            {
                "RGB" or "DeviceRGB" => 3,
                "CMYK" or "DeviceCMYK" => 4,
                "G" or "DeviceGray" => 1,
                _ => 0
            };
            if (channels > 0 && bits is 1 or 2 or 4 or 8 or 16)
            {
                long row = (width.Value * channels * bits + 7) / 8;
                if (row > (bytes.Length - start) / height.Value) throw MalformedInlineImage();
                return start + (int)(row * height.Value);
            }
        }

        // Filtered inline data has no declared length. PDF readers recognize the delimited EI marker.
        // Fail closed on ambiguous boundaries rather than interpreting image bytes as page instructions.
        int match = -1;
        for (int i = start + 1; i + 1 < bytes.Length; i++)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            if (bytes[i] != 'E' || bytes[i + 1] != 'I' || !IsSpace(bytes[i - 1]) ||
                (i + 2 < bytes.Length && !IsSpace(bytes[i + 2]))) continue;
            if (match >= 0)
                throw new PdfException(PdfErrorCode.UnsupportedFeature, "Ambiguous filtered inline image boundary.");
            match = i;
        }
        return match >= 0 ? match : throw MalformedInlineImage();
    }

    private static bool IsSpace(byte value) => value is 0 or 9 or 10 or 12 or 13 or 32;
    private static PdfException MalformedInlineImage() => new(PdfErrorCode.MalformedPdf, "Invalid inline image data.");
}
