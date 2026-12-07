namespace Blattkern;

internal sealed class ClassicIndex
{
    private const int MaxEntries = 250_000;
    internal const long MaxPdfBytes = 512L * 1024 * 1024;
    private readonly Dictionary<int, Entry> entries = [];
    internal PdfRef Root { get; }
    private readonly record struct Entry(long Offset, int Generation, bool InUse);

    internal ClassicIndex(PdfSyntax syntax, CancellationToken cancellationToken)
    {
        if (syntax.Length > MaxPdfBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, "PDF exceeds the input size limit.");
        if (syntax.Length < 9)
            throw Malformed("Missing PDF header.");
        ReadOnlySpan<byte> header = syntax.ReadBytes(0, 9);
        if (!header.StartsWith("%PDF-"u8) || header[6] != '.' || header[8] is not (10 or 13))
            throw Malformed("Invalid PDF header.");
        if (!(header[5] == '1' && header[7] is >= (byte)'4' and <= (byte)'7') &&
            !(header[5] == '2' && header[7] == '0'))
            throw new PdfException(PdfErrorCode.UnsupportedFeature, "Unsupported PDF version.");

        var (xrefOffset, footerOffset) = ReadFooter(syntax);
        syntax.Position = xrefOffset;
        byte xrefLead = syntax.ReadBytes(xrefOffset, 1)[0];
        if (xrefLead != 'x' || !syntax.TryReadKeyword("xref"))
        {
            if (xrefLead is >= (byte)'0' and <= (byte)'9')
            {
                var target = syntax.ReadIndirect(xrefOffset);
                if (target.StreamOffset.HasValue && target.Value is PdfDictionary dict &&
                    dict.Entries.GetValueOrDefault("Type") is PdfName { Value: "XRef" })
                    throw new PdfException(PdfErrorCode.UnsupportedFeature, "Cross-reference streams are unsupported.");
            }
            throw Malformed("startxref does not point to a cross-reference table.");
        }

        int sections = 0;
        long highestDirectOffset = 0;
        while (!syntax.TryReadKeyword("trailer"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++sections > MaxEntries)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Too many cross-reference subsections.");
            long first = syntax.ReadInteger();
            long count = syntax.ReadInteger();
            if (first < 0 || count <= 0 || first > int.MaxValue || count - 1 > int.MaxValue - first)
                throw Malformed("Invalid cross-reference subsection range.");
            if (count > MaxEntries - entries.Count)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Too many cross-reference entries.");
            long rowOffset = AfterSubsectionHeader(syntax);
            int rowBytes = checked((int)count * 20);
            if (rowOffset > footerOffset - rowBytes)
                throw Malformed("Truncated cross-reference subsection.");
            var rows = syntax.ReadBytes(rowOffset, rowBytes);
            for (int i = 0; i < (int)count; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                var row = rows.AsSpan(i * 20, 20);
                if (row[10] != ' ' || row[16] != ' ' || row[17] is not ((byte)'n' or (byte)'f') ||
                    !((row[18] == 13 && row[19] == 10) || (row[18] == ' ' && row[19] is 10 or 13)))
                    throw Malformed("Invalid cross-reference record.");
                long offset = ReadDigits(row[..10]);
                int generation = (int)ReadDigits(row[11..16]);
                bool inUse = row[17] == 'n';
                if (generation > ushort.MaxValue || (inUse && (offset < 9 || offset >= syntax.Length)))
                    throw Malformed("Invalid cross-reference offset or generation.");
                if (inUse) highestDirectOffset = Math.Max(highestDirectOffset, offset);
                if (!entries.TryAdd((int)first + i, new Entry(offset, generation, inUse)))
                    throw Malformed("Duplicate cross-reference entry.");
            }
            syntax.Position = rowOffset + rowBytes;
        }

        if (syntax.ReadValue() is not PdfDictionary trailer)
            throw Malformed("Invalid trailer dictionary.");
        if (trailer.Entries.GetValueOrDefault("Encrypt") is not (null or PdfNull))
            throw new PdfException(PdfErrorCode.ProtectedDocument, "Encrypted PDFs are unsupported.");
        if (trailer.Entries.GetValueOrDefault("Prev") is not (null or PdfNull) ||
            trailer.Entries.GetValueOrDefault("XRefStm") is not (null or PdfNull))
            throw new PdfException(PdfErrorCode.UnsupportedFeature, "Multiple revisions and hybrid references are unsupported.");
        if (sections != 1 || highestDirectOffset >= xrefOffset ||
            trailer.Entries.GetValueOrDefault("Size") is not PdfInteger size || size.Value != entries.Count ||
            !entries.TryGetValue(0, out var zero) || zero.InUse || zero.Generation != 65535)
            throw Malformed("Invalid original cross-reference table or trailer size.");
        Root = trailer.Entries.GetValueOrDefault("Root") as PdfRef ?? throw Malformed("Missing catalog reference.");
        if (!syntax.TryReadKeyword("startxref") || syntax.Position != footerOffset + 9)
            throw Malformed("Unexpected content between trailer and startxref.");
    }

    internal PdfIndirect Resolve(PdfRef reference, PdfSyntax syntax)
    {
        if (!entries.TryGetValue(reference.Number, out var entry) || !entry.InUse || entry.Generation != reference.Generation)
            throw Malformed($"Unavailable object {reference.Number} {reference.Generation}.");
        var obj = syntax.ReadIndirect(entry.Offset);
        if (obj.Reference != reference)
            throw Malformed($"Cross-reference identity mismatch for object {reference.Number} {reference.Generation}.");
        return obj;
    }

    private static long AfterSubsectionHeader(PdfSyntax syntax)
    {
        // The first fixed-width row starts immediately after the subsection header's EOL.
        long start = syntax.Position;
        var prefix = syntax.ReadBytes(start, (int)Math.Min(256, syntax.Length - start));
        int i = 0;
        while (i < prefix.Length && prefix[i] is 9 or 32) i++;
        if (i == prefix.Length || prefix[i] is not (10 or 13))
            throw Malformed("Invalid cross-reference subsection header.");
        if (prefix[i++] == 13 && i < prefix.Length && prefix[i] == 10) i++;
        return start + i;
    }

    private static (long XrefOffset, long FooterOffset) ReadFooter(PdfSyntax syntax)
    {
        // The supported slice requires a complete footer within the final 4 KiB.
        int count = (int)Math.Min(4096, syntax.Length);
        long start = syntax.Length - count;
        ReadOnlySpan<byte> tail = syntax.ReadBytes(start, count);
        int end = tail.Length;
        while (end > 0 && IsWhite(tail[end - 1])) end--;
        if (!tail[..end].EndsWith("%%EOF"u8)) throw Malformed("Missing final PDF EOF marker.");
        end -= 5;
        end = BeforeWhitespace(tail, end);
        int digitsEnd = end;
        while (end > 0 && tail[end - 1] is >= (byte)'0' and <= (byte)'9') end--;
        long offset = ReadDigits(tail[end..digitsEnd]);
        end = BeforeWhitespace(tail, end);
        if (!tail[..end].EndsWith("startxref"u8)) throw Malformed("Missing final startxref.");
        int marker = end - 9;
        if (marker == 0 || !IsWhite(tail[marker - 1]) || offset < 9 || offset >= start + marker)
            throw Malformed("Invalid startxref offset.");
        return (offset, start + marker);
    }

    private static int BeforeWhitespace(ReadOnlySpan<byte> bytes, int end)
    {
        int original = end;
        while (end > 0 && IsWhite(bytes[end - 1])) end--;
        return end < original ? end : throw Malformed("Invalid PDF footer separator.");
    }

    private static bool IsWhite(byte value) => value is 0 or 9 or 10 or 12 or 13 or 32;

    private static long ReadDigits(ReadOnlySpan<byte> digits)
    {
        if (digits.IsEmpty) throw Malformed("Missing decimal integer.");
        long result = 0;
        foreach (byte value in digits)
        {
            int digit = value - '0';
            if ((uint)digit > 9 || result > (long.MaxValue - digit) / 10)
                throw Malformed("Invalid decimal integer.");
            result = result * 10 + digit;
        }
        return result;
    }

    internal static PdfException Malformed(string message) => new(PdfErrorCode.MalformedPdf, message);
}
