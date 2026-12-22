using System.Globalization;
using System.Text;

namespace Blattkern;

// A replaced width moves every later glyph of its run. The content walk records where fonts without a
// program draw text, so an adjustment after each corrected glyph can restore the original text position.
internal sealed class PdfWidthCorrection
{
    // PDF 1.4 readers limit an array to 8,191 items. A longer run continues in the next TJ.
    private const int MaxArrayItems = 8191;

    /// <summary>The decoded bytes one stream contributes to the scanned content.</summary>
    internal readonly record struct Part(PdfRef Reference, int Start, int Length, bool Replaceable);

    /// <summary>A text-showing operation, with offsets relative to its stream.</summary>
    internal readonly record struct Use(int Start, int End, PdfRef Font, string Operator, PdfValue[] Operands);

    internal readonly record struct Revision(PdfRef Reference, byte[] Content, IReadOnlySet<int> Pages,
        IReadOnlySet<PdfRef> Fonts);

    internal sealed class Visit(ReadOnlyMemory<byte> content, IReadOnlyList<Part> parts)
    {
        internal ReadOnlyMemory<byte> Content => content;
        internal IReadOnlyList<Part> Parts => parts;
        internal List<Use>?[] Uses { get; } = new List<Use>?[parts.Count];
    }

    private sealed class Stream(ReadOnlyMemory<byte> content, List<Use> uses)
    {
        internal ReadOnlyMemory<byte> Content => content;
        internal List<Use> Uses => uses;
        internal SortedSet<int> Pages { get; } = [];
    }

    private static readonly List<Use> NoUses = [];
    private readonly Dictionary<PdfRef, Stream> streams = [];
    private readonly HashSet<PdfRef> refused = [];

    /// <summary>No font can be corrected. The walk left out content that may draw text, or an earlier
    /// correction of this document exceeded a limit.</summary>
    internal bool RefusesAll { get; set; }

    internal bool IsRefused(PdfRef font) => RefusesAll || refused.Contains(font);
    internal void Refuse(PdfRef font) => refused.Add(font);
    internal Visit Begin(ReadOnlyMemory<byte> content, IReadOnlyList<Part> parts) => new(content, parts);

    /// <summary>Records a text-showing operation. Only a font without a program can receive new widths.</summary>
    internal void Add(Visit visit, int start, int end, PdfRef font, string operation, IReadOnlyList<PdfValue> operands,
        bool correctable)
    {
        // Readers disagree on which string an operation with other operands shows.
        if (!IsWellFormed(operation, operands))
        {
            refused.Add(font);
            return;
        }
        if (!correctable || !ShowsGlyph(operands)) return;
        int low = 0, high = visit.Parts.Count - 1, index = -1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            if (visit.Parts[middle].Start <= start)
            {
                index = middle;
                low = middle + 1;
            }
            else high = middle - 1;
        }
        // Each stream is replaced on its own. Operands that continue in the next page stream
        // cannot be rewritten in place.
        if (index < 0 || end > visit.Parts[index].Start + visit.Parts[index].Length || !visit.Parts[index].Replaceable)
        {
            refused.Add(font);
            return;
        }
        int origin = visit.Parts[index].Start;
        (visit.Uses[index] ??= []).Add(new(start - origin, end - origin, font, operation, [.. operands]));
    }

    internal void End(Visit visit, int page)
    {
        for (int i = 0; i < visit.Parts.Count; i++)
        {
            var part = visit.Parts[i];
            var uses = visit.Uses[i] ?? NoUses;
            if (!streams.TryGetValue(part.Reference, out var stream))
            {
                stream = new(uses.Count == 0 ? default : visit.Content.Slice(part.Start, part.Length), uses);
                streams.Add(part.Reference, stream);
            }
            else if (!SameFonts(stream.Uses, uses))
            {
                // A shared form or page stream reached with another selected font needs different
                // adjustments for the same bytes.
                foreach (var use in stream.Uses) refused.Add(use.Font);
                foreach (var use in uses) refused.Add(use.Font);
                continue;
            }
            stream.Pages.Add(page);
        }
    }

    private static bool SameFonts(List<Use> first, List<Use> second)
    {
        if (first.Count != second.Count) return false;
        for (int i = 0; i < first.Count; i++)
            if (first[i].Start != second[i].Start || first[i].End != second[i].End || first[i].Font != second[i].Font)
                return false;
        return true;
    }

    /// <summary>A stream that declares another role, such as an image or an embedded file, keeps its bytes.</summary>
    internal static bool IsContent(PdfIndirect stream)
    {
        var entries = ((PdfDictionary)stream.Value).Entries;
        return entries.GetValueOrDefault("Type") is null or PdfName { Value: "XObject" or "Pattern" } &&
            entries.GetValueOrDefault("Subtype") is null or PdfName { Value: "Form" };
    }

    internal static bool ShowsGlyph(IReadOnlyList<PdfValue> operands) => operands.Any(operand => operand is PdfArray array
        ? array.Items.Any(item => item is PdfString { Bytes.Length: > 0 })
        : operand is PdfString { Bytes.Length: > 0 });

    private static bool IsNumber(PdfValue value) => value is PdfInteger or PdfReal { Lexeme: not null };

    private static bool IsWellFormed(string operation, IReadOnlyList<PdfValue> operands) => operation switch
    {
        "Tj" or "'" => operands is [PdfString],
        "\"" => operands is [var word, var character, PdfString] && IsNumber(word) && IsNumber(character),
        "TJ" => operands is [PdfArray array] && array.Items.All(item => item is PdfString || IsNumber(item)),
        _ => false
    };

    /// <summary>Returns each stream that shows a corrected code, in object order. For each font, offsets
    /// holds the TJ number to insert after a corrected code, indexed by code.</summary>
    internal IEnumerable<Revision> Revise(IReadOnlyDictionary<PdfRef, string?[]> offsets, CancellationToken cancellation)
    {
        foreach (var (reference, stream) in streams.OrderBy(pair => pair.Key.Number))
        {
            cancellation.ThrowIfCancellationRequested();
            var fonts = new HashSet<PdfRef>();
            if (Revise(stream, offsets, fonts, cancellation) is { } content)
                yield return new(reference, content, stream.Pages, fonts);
        }
    }

    private static byte[]? Revise(Stream stream, IReadOnlyDictionary<PdfRef, string?[]> offsets,
        HashSet<PdfRef> fonts, CancellationToken cancellation)
    {
        var content = stream.Content.Span;
        MemoryStream? output = null;
        int position = 0;
        foreach (var use in stream.Uses)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!offsets.TryGetValue(use.Font, out var codes) || !ShowsAny(use, codes)) continue;
            output ??= new MemoryStream(content.Length);
            output.Write(content[position..use.Start]);
            WriteText(output, use, codes);
            position = use.End;
            fonts.Add(use.Font);
            CheckLength(output);
        }
        if (output is null) return null;
        output.Write(content[position..]);
        CheckLength(output);
        return output.ToArray();

        // The repaired carrier must stay within the reader's own decoded stream limit.
        static void CheckLength(MemoryStream output)
        {
            if (output.Length > PdfStreams.MaxDecodedBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Repositioned content exceeds the stream size limit.");
        }
    }

    private static IReadOnlyList<PdfValue> Elements(Use use) =>
        use.Operands[^1] is PdfArray array ? array.Items : use.Operands[^1..];

    private static bool ShowsAny(Use use, string?[] codes)
    {
        foreach (var element in Elements(use))
        {
            if (element is not PdfString text) continue;
            foreach (byte code in text.Bytes)
                if (codes[code] is not null) return true;
        }
        return false;
    }

    // Tj, ' and " become TJ. The original adjustments keep their tokens, and each corrected glyph is
    // followed by its own number. ' and " first spell out the line move and spacing they imply.
    private static void WriteText(MemoryStream output, Use use, string?[] codes)
    {
        int items = 0;
        if (use.Operator == "\"") Ascii($"{Token(use.Operands[0])} Tw {Token(use.Operands[1])} Tc");
        // The operation can directly follow a delimiter of the preceding operand.
        if (use.Operator is "'" or "\"") Ascii(" T* ");
        output.WriteByte((byte)'[');
        foreach (var element in Elements(use))
        {
            if (element is not PdfString text)
            {
                Next();
                Ascii(Token(element));
                continue;
            }
            var bytes = text.Bytes.AsSpan();
            int start = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (codes[bytes[i]] is not { } offset) continue;
                Next();
                Literal(bytes[start..(i + 1)]);
                Next();
                Ascii(offset);
                start = i + 1;
            }
            if (start < bytes.Length)
            {
                Next();
                Literal(bytes[start..]);
            }
        }
        Ascii("] TJ");

        void Next()
        {
            if (items == MaxArrayItems)
            {
                Ascii("] TJ [");
                items = 0;
            }
            else if (items > 0) output.WriteByte((byte)' ');
            items++;
        }

        void Ascii(string text) => output.Write(Encoding.ASCII.GetBytes(text));

        void Literal(ReadOnlySpan<byte> bytes)
        {
            output.WriteByte((byte)'(');
            foreach (byte value in bytes)
            {
                if (value is (byte)'(' or (byte)')' or (byte)'\\')
                {
                    output.WriteByte((byte)'\\');
                    output.WriteByte(value);
                }
                else if (value is >= 32 and <= 126) output.WriteByte(value);
                else
                {
                    // An unescaped CR would read back as LF.
                    output.WriteByte((byte)'\\');
                    output.WriteByte((byte)('0' + (value >> 6)));
                    output.WriteByte((byte)('0' + ((value >> 3) & 7)));
                    output.WriteByte((byte)('0' + (value & 7)));
                }
            }
            output.WriteByte((byte)')');
        }
    }

    private static string Token(PdfValue number) => number is PdfInteger integer
        ? integer.Value.ToString(CultureInfo.InvariantCulture)
        : ((PdfReal)number).Lexeme!;
}
