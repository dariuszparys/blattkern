using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Blattkern;

internal static class PdfRevisionWriter
{
    private const int ChunkSize = 64 * 1024;
    private static readonly byte[] LineFeed = [(byte)'\n'];
    private static readonly byte[] StreamEnd = "\nendstream\nendobj\n"u8.ToArray();
    private readonly record struct XrefRow(PdfRef Reference, long Offset);

    internal static void Write(PdfIndex index, PdfSyntax syntax, IReadOnlyList<PdfWriteObject> objects,
        Stream destination, PdfWriteOptions options)
    {
        syntax.Cancellation.ThrowIfCancellationRequested();
        index.CheckAppendCapacity(checked(objects.Count + (index.UsesXrefStream ? 1 : 0)));
        bool archival = options.IsPdfA3 || options.Conversion is not null;
        var existingId = PermanentId(index, syntax, options.IsPdfA3);
        var parts = new List<ReadOnlyMemory<byte>> { LineFeed };
        var rows = new List<XrefRow>();
        long offset = syntax.Length + 1;
        bool binary = index.UsesXrefStream;
        foreach (var obj in objects.OrderBy(obj => obj.Reference.Number))
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (rows.Count > 0 && rows[^1].Reference.Number == obj.Reference.Number)
                throw PdfIndex.Malformed("Conflicting roles for an indirect object in the attachment update.");
            rows.Add(new XrefRow(obj.Reference, offset));
            if (obj.Data is { } data)
            {
                if (obj.Value is not PdfDictionary dictionary)
                    throw new InvalidOperationException("A stream object needs a dictionary.");
                var fields = new Dictionary<string, PdfValue>(dictionary.Entries) { ["Length"] = new PdfInteger(data.Length) };
                Add(EncodeObject(obj.Reference, new PdfDictionary(fields), "\nstream\n"));
                Add(data);
                Add(StreamEnd);
                if (!binary) binary = HasBinaryData(data.Span, syntax.Cancellation);
            }
            else Add(EncodeObject(obj.Reference, obj.Value, "\nendobj\n"));
        }
        if (rows.Count == 0) throw new InvalidOperationException("No revised objects were planned.");
        if ((binary || archival) && !HasBinaryMarker(index, syntax, archival))
            throw new PdfException(PdfErrorCode.UnsupportedFeature, archival
                ? "PDF/A-3 requires four binary characters at the start of the header comment."
                : "A binary revision requires a binary header comment.");

        long size = Math.Max(index.Size, (long)rows[^1].Reference.Number + 1);
        long xrefOffset = offset;
        if (index.UsesXrefStream)
        {
            if (size > int.MaxValue) throw Limit("No object number remains for the cross-reference stream.");
            rows.Add(new XrefRow(new PdfRef((int)size, 0), xrefOffset));
            size++;
        }
        if (archival && size > int.MaxValue) throw Limit("Trailer size exceeds the PDF/A-3 integer limit.");
        // Hex-encoded IDs have fixed serialized lengths, so this is the exact final byte count.
        byte[] placeholder = new byte[16];
        byte[] preview = Tail(index, rows, size, xrefOffset, existingId ?? placeholder, placeholder);
        CheckSize(xrefOffset + preview.Length);
        index.CheckAppendedSection(preview, xrefOffset, syntax.Cancellation);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[(int)Math.Min(ChunkSize, syntax.Length)];
        for (long position = 0; position < syntax.Length;)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            int count = (int)Math.Min(buffer.Length, syntax.Length - position);
            var chunk = buffer.AsSpan(0, count);
            syntax.ReadBytes(position, chunk);
            hash.AppendData(chunk);
            destination.Write(chunk);
            position += count;
        }
        byte[]? firstId = existingId ?? (options.Conversion is null ? hash.GetCurrentHash()[..16] : null);
        foreach (var part in parts)
        {
            var remaining = part.Span;
            while (!remaining.IsEmpty)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                var chunk = remaining[..Math.Min(ChunkSize, remaining.Length)];
                hash.AppendData(chunk);
                destination.Write(chunk);
                remaining = remaining[chunk.Length..];
            }
        }
        byte[] secondId = hash.GetHashAndReset()[..16];
        byte[] finalTail = Tail(index, rows, size, xrefOffset, firstId ?? secondId, secondId);
        syntax.Cancellation.ThrowIfCancellationRequested();
        destination.Write(finalTail);

        void Add(ReadOnlyMemory<byte> part)
        {
            offset += part.Length;
            CheckSize(offset);
            parts.Add(part);
        }
    }

    private static byte[]? PermanentId(PdfIndex index, PdfSyntax syntax, bool required)
    {
        var value = Resolve(index.Trailer.Entries.GetValueOrDefault("ID"));
        if (value is null or PdfNull)
        {
            if (required) throw PdfIndex.Malformed("This carrier requires an existing document ID.");
            return null;
        }
        if (value is not PdfArray { Items.Count: 2 } ids ||
            Resolve(ids.Items[0]) is not PdfString { Bytes.Length: > 0 } first ||
            Resolve(ids.Items[1]) is not PdfString { Bytes.Length: > 0 })
            throw PdfIndex.Malformed("Invalid trailer ID array.");
        return first.Bytes;

        PdfValue? Resolve(PdfValue? candidate)
        {
            if (candidate is not PdfRef reference) return candidate;
            var obj = index.Resolve(reference, syntax);
            if (obj.StreamOffset != null) throw PdfIndex.Malformed("Invalid trailer ID object.");
            return obj.Value;
        }
    }

    private static bool HasBinaryData(ReadOnlySpan<byte> bytes, CancellationToken cancellation)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            if ((i & 65535) == 0) cancellation.ThrowIfCancellationRequested();
            byte value = bytes[i];
            if (value is not (9 or 10 or 12 or 13 or (>= 32 and <= 126))) return true;
        }
        return false;
    }

    private static bool HasBinaryMarker(PdfIndex index, PdfSyntax syntax, bool pdfA3)
    {
        byte[] start = syntax.ReadBytes(0, (int)Math.Min(16, syntax.Length));
        int pos = start[8] == 13 && start.Length > 9 && start[9] == 10 ? 10 : 9;
        if (pos >= start.Length || start[pos++] != '%') return false;
        var catalog = (PdfDictionary)index.Resolve(index.Root, syntax).Value;
        var version = catalog.Entries.GetValueOrDefault("Version");
        if (version is PdfRef reference) version = index.Resolve(reference, syntax).Value;
        bool strict = pdfA3 || index.HeaderVersion >= 20 || version is PdfName { Value: "2.0" };
        Span<byte> window = stackalloc byte[512];
        int binary = 0;
        while (pos < syntax.Length)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            int count = (int)Math.Min(window.Length, syntax.Length - pos);
            syntax.ReadBytes(pos, window[..count]);
            foreach (byte value in window[..count])
            {
                if (value >= 128)
                {
                    if (++binary == 4) return true;
                }
                else if (strict || value is 10 or 13) return false;
            }
            pos += count;
        }
        return false;
    }

    private static byte[] Tail(PdfIndex index, List<XrefRow> rows, long size, long offset, byte[] firstId, byte[] secondId)
    {
        var trailer = new Dictionary<string, PdfValue>(index.Trailer.Entries);
        trailer.Remove("XRefStm");
        trailer["Root"] = index.Root;
        trailer["Size"] = new PdfInteger(size);
        trailer["Prev"] = new PdfInteger(index.LatestOffset);
        trailer["ID"] = new PdfArray([new PdfString(firstId), new PdfString(secondId)]);
        var text = new StringBuilder();
        byte[]? records = index.UsesXrefStream ? new byte[checked(rows.Count * 11)] : null;
        var ranges = new List<PdfValue>();
        if (records == null) text.Append("xref\n");

        for (int start = 0; start < rows.Count;)
        {
            int end = start + 1;
            while (end < rows.Count && (long)rows[end - 1].Reference.Number + 1 == rows[end].Reference.Number) end++;
            if (records != null)
            {
                ranges.Add(new PdfInteger(rows[start].Reference.Number));
                ranges.Add(new PdfInteger(end - start));
            }
            else text.Append(CultureInfo.InvariantCulture, $"{rows[start].Reference.Number} {end - start}\n");
            for (int i = start; i < end; i++)
            {
                var row = rows[i];
                if (records == null)
                {
                    if (row.Offset > 9_999_999_999L) throw Limit("Offset exceeds classic cross-reference width.");
                    text.Append(CultureInfo.InvariantCulture, $"{row.Offset:D10} {row.Reference.Generation:D5} n \n");
                }
                else
                {
                    var record = records.AsSpan(i * 11, 11);
                    record[0] = 1;
                    BinaryPrimitives.WriteUInt64BigEndian(record[1..9], (ulong)row.Offset);
                    BinaryPrimitives.WriteUInt16BigEndian(record[9..], checked((ushort)row.Reference.Generation));
                }
            }
            start = end;
        }
        if (records == null)
        {
            text.Append("trailer\n");
            AppendValue(text, new PdfDictionary(trailer));
            text.Append(CultureInfo.InvariantCulture, $"\nstartxref\n{offset}\n%%EOF\n");
            return Encoding.ASCII.GetBytes(text.ToString());
        }
        trailer["Type"] = new PdfName("XRef");
        trailer["W"] = new PdfArray([new PdfInteger(1), new PdfInteger(8), new PdfInteger(2)]);
        trailer["Index"] = new PdfArray(ranges);
        trailer["Length"] = new PdfInteger(records.Length);
        using var output = new MemoryStream();
        output.Write(EncodeObject(rows[^1].Reference, new PdfDictionary(trailer), "\nstream\n"));
        output.Write(records);
        output.Write(StreamEnd);
        output.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"startxref\n{offset}\n%%EOF\n")));
        return output.ToArray();
    }

    private static byte[] EncodeObject(PdfRef reference, PdfValue value, string ending)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{reference.Number} {reference.Generation} obj\n");
        AppendValue(text, value);
        text.Append(ending);
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static void AppendValue(StringBuilder text, PdfValue value)
    {
        int remaining = PdfSyntax.MaxValueCount;
        // The reader starts measuring at the delimiter after 'obj' or 'trailer'.
        int end = checked(text.Length + PdfSyntax.MaxObjectSyntaxLength - 1);
        AppendValue(text, value, 0, end, ref remaining);
    }

    private static void AppendValue(StringBuilder text, PdfValue value, int depth, int end, ref int remaining)
    {
        if (depth > PdfSyntax.MaxDepth || --remaining < 0) throw Limit("Serialized object exceeds the depth or item limit.");
        switch (value)
        {
            case PdfRef reference:
                text.Append(CultureInfo.InvariantCulture, $"{reference.Number} {reference.Generation} R");
                break;
            case PdfInteger number: text.Append(number.Value.ToString(CultureInfo.InvariantCulture)); break;
            case PdfReal { Lexeme: { } token }: text.Append(token); break;
            case PdfName name: AppendName(text, name.Value); break;
            case PdfString str:
                if (str.Bytes.Length > PdfSyntax.MaxStringLength) throw Limit("Serialized PDF string exceeds the size limit.");
                text.Append('<').Append(Convert.ToHexString(str.Bytes)).Append('>');
                break;
            case PdfBoolean flag: text.Append(flag.Value ? "true" : "false"); break;
            case PdfNull: text.Append("null"); break;
            case PdfArray array:
                text.Append('[');
                for (int i = 0; i < array.Items.Count; i++)
                {
                    if (i != 0) text.Append(' ');
                    AppendValue(text, array.Items[i], depth + 1, end, ref remaining);
                }
                text.Append(']');
                break;
            case PdfDictionary dictionary:
                text.Append("<<");
                foreach (var (key, item) in dictionary.Entries.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    text.Append(' ');
                    AppendName(text, key);
                    text.Append(' ');
                    AppendValue(text, item, depth + 1, end, ref remaining);
                }
                text.Append(" >>");
                break;
            default: throw new InvalidOperationException("Unrepresentable PDF value.");
        }
        if (text.Length > end) throw Limit("Serialized PDF object exceeds the syntax byte limit.");
    }

    private static void AppendName(StringBuilder text, string name)
    {
        text.Append('/');
        int start = text.Length;
        foreach (char value in name)
        {
            if (value is > (char)255 or (char)0) throw PdfIndex.Malformed("Invalid PDF name.");
            if (value is >= '!' and <= '~' && "()<>[]{}/%#".IndexOf(value) < 0) text.Append(value);
            else text.Append('#').Append(((byte)value).ToString("X2", CultureInfo.InvariantCulture));
            if (text.Length - start > PdfSyntax.MaxTokenLength) throw Limit("Serialized PDF name exceeds the token limit.");
        }
    }

    private static void CheckSize(long size)
    {
        if (size > PdfIndex.MaxPdfBytes) throw Limit("Incremental output exceeds the PDF size limit.");
    }

    private static PdfException Limit(string message) => new(PdfErrorCode.LimitExceeded, message);
}
