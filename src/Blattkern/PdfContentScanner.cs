namespace Blattkern;

/// <summary>Tokenizes a decoded content stream. Strings, arrays and dictionaries are complete operands.</summary>
internal static class PdfContentScanner
{
    /// <summary>Start is the offset of the first operand, or of the operator when it has none.
    /// End is the offset after the operator.</summary>
    internal delegate void Operation(string name, IReadOnlyList<PdfValue> operands, int start, int end);

    internal static void Scan(ReadOnlyMemory<byte> bytes, Action<string, IReadOnlyList<PdfValue>> operation, PdfSyntax syntax) =>
        Scan(bytes, (name, operands, _, _) => operation(name, operands), syntax);

    internal static void Scan(ReadOnlyMemory<byte> bytes, Operation operation, PdfSyntax syntax)
    {
        using var tokens = syntax.DecodedSlice(bytes);
        var operands = new List<PdfValue>();
        long first = 0;
        while (!tokens.AtEnd())
        {
            // AtEnd has skipped white space and comments, so this is the first byte of the token.
            long start = tokens.Position;
            string token = tokens.ReadToken();
            if (token[0] is '/' or '(' or '<' or '[' or '+' or '-' or '.' or >= '0' and <= '9' ||
                token is "true" or "false" or "null")
            {
                if (operands.Count >= PdfSyntax.MaxValueCount)
                    throw new PdfException(PdfErrorCode.LimitExceeded, "Too many content stream operands.");
                if (operands.Count == 0) first = start;
                tokens.Position = start;
                operands.Add(tokens.ReadValue());
                continue;
            }

            tokens.ChargeWorkItem();
            operation(token, operands, (int)(operands.Count == 0 ? start : first), (int)tokens.Position);
            if (token == "ID")
            {
                int end = InlineImageEnd(bytes, checked((int)tokens.Position), operands, syntax);
                tokens.Position = end;
                tokens.RequireKeyword("EI");
                operands.Clear();
                operation("EI", operands, end, (int)tokens.Position);
            }
            operands.Clear();
        }
    }

    private static int InlineImageEnd(ReadOnlyMemory<byte> content, int start, IReadOnlyList<PdfValue> entries,
        PdfSyntax syntax)
    {
        var bytes = content.Span;
        var cancellation = syntax.Cancellation;
        if (start >= bytes.Length || !PdfSyntax.IsWhitespace(bytes[start])) throw MalformedInlineImage();
        if (bytes[start++] == '\r' && start < bytes.Length && bytes[start] == '\n') start++;
        // For unfiltered images the geometry determines the end, even if the pixels contain " EI ".
        var fields = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < entries.Count; i += 2)
            if (entries[i] is PdfName key) fields[key.Value] = entries[i + 1];
        PdfValue? Field(string shortName, string longName) =>
            fields.GetValueOrDefault(shortName) ?? fields.GetValueOrDefault(longName);
        var filters = Field("F", "Filter");
        var firstFilter = filters is PdfArray { Items.Count: > 0 } chain ? chain.Items[0] : filters;
        if (firstFilter is PdfName { Value: "FlateDecode" or "Fl" })
            return start + PdfStreams.InlineFlateEnd(content[start..], syntax);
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

        // Without a known length or filter terminator, require a unique delimited EI.
        int match = FindImageMarker(bytes, start + 1, cancellation);
        if (match < 0) throw MalformedInlineImage();
        if (FindImageMarker(bytes, match + 2, cancellation) >= 0)
            throw new PdfException(PdfErrorCode.UnsupportedFeature, "Ambiguous filtered inline image boundary.");
        return match;
    }

    internal static int FindImageMarker(ReadOnlySpan<byte> bytes, int first, CancellationToken cancellation)
    {
        for (int i = first; i + 1 < bytes.Length; i++)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            if (bytes[i] != 'E' || bytes[i + 1] != 'I' || !PdfSyntax.IsWhitespace(bytes[i - 1]) ||
                (i + 2 < bytes.Length && !PdfSyntax.IsWhitespace(bytes[i + 2]))) continue;
            return i;
        }
        return -1;
    }

    private static PdfException MalformedInlineImage() => new(PdfErrorCode.MalformedPdf, "Invalid inline image data.");
}
