namespace Blattkern;

internal static partial class PdfStreams
{
    internal static ReadOnlyMemory<byte> ReadEmbedded(PdfIndirect obj, PdfSyntax syntax, Func<PdfRef, PdfIndirect> resolve)
    {
        var dictionary = (PdfDictionary)obj.Value;
        var filter = Resolve(dictionary.Entries.GetValueOrDefault("Filter"), resolve);
        if (filter is null or PdfNull or PdfName { Value: "FlateDecode" } or PdfArray { Items.Count: 0 }
            or PdfArray { Items: [PdfName { Value: "FlateDecode" }] })
            return ReadOwned(obj, syntax, resolve);

        if (dictionary.Entries.GetValueOrDefault("F") is not (null or PdfNull))
            throw Unsupported("External stream data is unsupported.");
        IReadOnlyList<PdfValue> filters = filter is PdfArray array ? array.Items : [filter];
        if (filters.Count > 8) throw Limit("Embedded stream filter chain is too long.");
        var parameters = Resolve(dictionary.Entries.GetValueOrDefault("DecodeParms"), resolve);
        if (parameters is PdfArray parameterArray && parameterArray.Items.Count != filters.Count)
            throw Malformed("Decode parameters do not match the filter count.");

        long length = Integer(dictionary, "Length", resolve);
        long offset = obj.StreamOffset!.Value;
        syntax.VerifyStreamEnd(offset, length);
        if (length > MaxDecodedBytes) throw Limit("Encoded attachment exceeds the buffered filter limit.");
        syntax.ChargeEncoded(length);
        if (obj.Security is not null && filters.Any(item => Resolve(item, resolve) is PdfName { Value: "Crypt" }))
            throw Unsupported("Explicit per-stream crypt filters are outside the empty-password reader profile.");
        ReadOnlyMemory<byte> data = obj.Security is { } security
            ? security.Decrypt(syntax.ReadSpan(offset, (int)length), syntax)
            : syntax.ReadBytes(offset, (int)length);
        for (int i = 0; i < filters.Count; i++)
        {
            var settings = parameters is PdfArray values ? Resolve(values.Items[i], resolve) : parameters;
            if (settings is not (null or PdfNull) && !(settings is PdfDictionary dict && Integer(dict, "Predictor", resolve, 1) == 1))
                throw Unsupported("Unsupported embedded file decode parameters.");
            var name = Resolve(filters[i], resolve) as PdfName ?? throw Malformed("Expected a PDF filter name.");
            if (name.Value is "FlateDecode" or "Fl")
            {
                using var buffer = syntax.DecodedSlice(data);
                data = Inflate(buffer, new Encoding(0, data.Length, true, false), destination: null, expectedBytes: null);
            }
            else if (name.Value is "LZWDecode" or "LZW")
            {
                long earlyChange = settings is PdfDictionary options ? Integer(options, "EarlyChange", resolve, 1) : 1;
                data = DecodeLzw(data.Span, earlyChange, syntax);
            }
            else
                data = DecodeAscii(data.Span, name.Value, syntax);
        }
        return data;
    }

    private static ReadOnlyMemory<byte> DecodeAscii(ReadOnlySpan<byte> input, string name, PdfSyntax syntax)
    {
        bool hex = name is "ASCIIHexDecode" or "AHx";
        if (!hex && name is not ("ASCII85Decode" or "A85"))
            throw Unsupported($"Unsupported embedded file filter /{name}.");
        using var output = new MemoryStream();
        int digits = 0;
        ulong number = 0;
        for (int i = 0; i < input.Length; i++)
        {
            if ((i & 4095) == 0) syntax.Cancellation.ThrowIfCancellationRequested();
            byte c = input[i];
            if (c is 0 or 9 or 10 or 12 or 13 or 32) continue;
            if (hex)
            {
                if (c == '>') break;
                int digit = c switch { >= 48 and <= 57 => c - 48, >= 65 and <= 70 => c - 55, >= 97 and <= 102 => c - 87, _ => -1 };
                if (digit < 0) throw Malformed("Invalid ASCIIHex digit.");
                number = number * 16 + (uint)digit;
                if (++digits == 2) Emit(number, 1);
            }
            else
            {
                if (c == '~' && i + 1 < input.Length && input[i + 1] == '>') break;
                if (c == 'z' && digits == 0) { Emit(0, 4); continue; }
                if (c is < 33 or > 117) throw Malformed("Invalid ASCII85 digit.");
                number = number * 85 + (uint)(c - 33);
                if (++digits == 5) Emit(number, 4);
            }
        }
        if (digits > 0)
        {
            if (hex) Emit(number * 16, 1);
            else
            {
                if (digits == 1) throw Malformed("Incomplete ASCII85 group.");
                int count = digits - 1;
                for (int i = digits; i < 5; i++) number = number * 85 + 84;
                if (number > uint.MaxValue) throw Malformed("ASCII85 group exceeds 32 bits.");
                Emit(number >> (8 * (4 - count)), count);
            }
        }
        return output.GetBuffer().AsMemory(0, (int)output.Length);

        void Emit(ulong group, int count)
        {
            if (group > uint.MaxValue) throw Malformed("ASCII85 group exceeds 32 bits.");
            if (output.Length + count > MaxDecodedBytes) throw Limit("Stream exceeds the decoded size limit.");
            syntax.ChargeDecoded(count);
            for (int shift = (count - 1) * 8; shift >= 0; shift -= 8)
                output.WriteByte((byte)(group >> shift));
            digits = 0;
            number = 0;
        }
    }
}
