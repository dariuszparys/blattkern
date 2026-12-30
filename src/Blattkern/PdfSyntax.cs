using System.Buffers;
using System.Globalization;
using System.Text;

namespace Blattkern;

internal abstract record PdfValue;
internal sealed record PdfRef(int Number, int Generation) : PdfValue;
internal sealed record PdfDictionary(IReadOnlyDictionary<string, PdfValue> Entries) : PdfValue;
internal sealed record PdfArray(IReadOnlyList<PdfValue> Items) : PdfValue;
internal sealed record PdfString(byte[] Bytes) : PdfValue;
internal sealed record PdfName(string Value) : PdfValue;
internal sealed record PdfInteger(long Value) : PdfValue;
internal sealed record PdfReal(double Value) : PdfValue
{
    internal string? Lexeme { get; init; }
}
internal sealed record PdfBoolean(bool Value) : PdfValue;
internal sealed record PdfNull : PdfValue;
internal sealed record PdfIndirect(PdfRef Reference, PdfValue Value, long? StreamOffset)
{
    internal bool IsCompressed { get; init; }
    internal PdfObjectCipher? Security { get; init; }
    /// <summary>The file encrypts only embedded files, and nothing marks this stream as one.</summary>
    internal bool IsEncryptionUnclear { get; init; }
}

internal enum PdfA3Delimiter { Object, Stream }

internal sealed class PdfSyntax : IDisposable
{
    internal const int MaxDepth = 64;
    internal const int MaxValueCount = 65_536;
    internal const int MaxTokenLength = 65_536;
    internal const int MaxStringLength = 1 << 20;
    internal const int MaxObjectSyntaxLength = 4 << 20;
    private const int CopyChunkSize = 64 << 10;
    private readonly Stream? input;
    private readonly CancellationToken cancellation;
    private ReadOnlyMemory<byte> window;
    private byte[]? refillBuffer;
    private readonly OperationBudget budget;
    private long windowStart;
    private int windowLength;
    private long position;
    private long objectEndLimit = long.MaxValue;

    private sealed class OperationBudget(int values)
    {
        public long SyntaxBytes = 64L << 20;
        public int Values = values;
        public long EncodedBytes = 512L << 20;
        public long DecodedBytes = 256L << 20;
        public bool Exhausted;
        public readonly HashSet<PdfRef> References = [];
    }

    /// <summary>The operation has used up its budget, as opposed to a single object that exceeds its own limit.</summary>
    internal bool IsExhausted => budget.Exhausted;

    /// <summary>Whether the error concerns one value, so that the operation can go on without it.</summary>
    internal bool IsLocal(PdfException error) => error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature ||
        (error.Code is PdfErrorCode.LimitExceeded && !IsExhausted);

    internal readonly record struct RemainingBudget(long SyntaxBytes, int Values, long EncodedBytes, long DecodedBytes);
    internal RemainingBudget Remaining => new(budget.SyntaxBytes, budget.Values, budget.EncodedBytes, budget.DecodedBytes);

    internal readonly struct ReferenceScope(HashSet<PdfRef> references, PdfRef reference) : IDisposable
    {
        public void Dispose() => references.Remove(reference);
    }

    internal ReferenceScope EnterReference(PdfRef reference)
    {
        if (budget.References.Count >= MaxDepth)
            throw Limit("Object reference depth exceeds the limit");
        if (!budget.References.Add(reference))
            throw Malformed("Cycle in indirect object references");
        return new ReferenceScope(budget.References, reference);
    }

    public PdfSyntax(Stream input, int maximumParsedValues, CancellationToken cancellationToken)
    {
        cancellation = cancellationToken;
        budget = new OperationBudget(maximumParsedValues);
        Length = input.Length;
        if (input is ReadOnlyPdfMemory borrowed)
        {
            window = borrowed.Bytes;
            windowLength = window.Length;
        }
        else
        {
            this.input = input;
            refillBuffer = ArrayPool<byte>.Shared.Rent(8192);
            window = refillBuffer;
        }
    }

    // Parse a planned xref section in memory at the absolute offset it will have in the file.
    internal PdfSyntax(byte[] tail, long offset, RemainingBudget remaining, CancellationToken token)
    {
        cancellation = token;
        window = tail;
        position = windowStart = offset;
        windowLength = tail.Length;
        Length = offset + tail.Length;
        budget = new OperationBudget(remaining.Values)
        {
            SyntaxBytes = remaining.SyntaxBytes,
            EncodedBytes = remaining.EncodedBytes, DecodedBytes = remaining.DecodedBytes
        };
    }

    private PdfSyntax(PdfSyntax parent, ReadOnlyMemory<byte> bytes)
    {
        budget = parent.budget;
        cancellation = parent.cancellation;
        window = bytes;
        windowLength = bytes.Length;
        Length = bytes.Length;
    }

    internal PdfSyntax DecodedSlice(byte[] bytes, int start, int count) => new(this, bytes.AsMemory(start, count));
    internal PdfSyntax DecodedSlice(ReadOnlyMemory<byte> bytes) => new(this, bytes);
    internal PdfObjectStreams.Container? CachedContainer { get; set; }
    internal CancellationToken Cancellation => cancellation;

    public void Dispose()
    {
        if (refillBuffer is not { } buffer) return;
        refillBuffer = null;
        window = default;
        windowLength = 0;
        ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
    }

    // Parsed values and executed operators consume a common bound across all nested content streams.
    internal void ChargeWorkItem()
    {
        if (budget.Values == 0)
            throw Exhausted("Operation exceeds the total parsed value and operator limit");
        budget.Values--;
    }

    internal void ChargeEncoded(long bytes)
    {
        if (bytes < 0 || bytes > budget.EncodedBytes)
            throw Exhausted("Encoded stream data exceeds the operation limit");
        budget.EncodedBytes -= bytes;
    }

    internal void CheckDecodedBudget(long bytes)
    {
        if (bytes < 0 || bytes > budget.DecodedBytes)
            throw Exhausted("Decoded data exceeds the operation limit");
    }

    internal void ChargeDecoded(long bytes)
    {
        CheckDecodedBudget(bytes);
        budget.DecodedBytes -= bytes;
    }

    internal bool AtEnd()
    {
        SkipTrivia();
        return Peek() < 0;
    }

    public long Length { get; }
    public long Position
    {
        get => position;
        set
        {
            CheckRange(value, 0);
            position = value;
        }
    }

    public byte[] ReadBytes(long offset, int count)
    {
        CheckRange(offset, count);
        cancellation.ThrowIfCancellationRequested();
        var result = new byte[count];
        ReadBytes(offset, result.AsSpan());
        return result;
    }

    // The returned range stays valid across other positional reads, including refills of a stream-backed cursor.
    internal ReadOnlySpan<byte> ReadSpan(long offset, int count)
    {
        CheckRange(offset, count);
        cancellation.ThrowIfCancellationRequested();
        return input == null ? window.Span.Slice((int)(offset - windowStart), count) : ReadBytes(offset, count);
    }

    internal void ReadBytes(long offset, Span<byte> result)
    {
        CheckRange(offset, result.Length);
        int copied = 0;
        while (copied < result.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            int available = LoadWindow(offset + copied);
            int length = Math.Min(Math.Min(available, CopyChunkSize), result.Length - copied);
            window.Span.Slice((int)(offset + copied - windowStart), length).CopyTo(result[copied..]);
            copied += length;
        }
    }

    public void CopyBytesTo(long offset, long count, Stream destination, CancellationToken cancellationToken = default)
    {
        CheckRange(offset, count);
        cancellationToken.ThrowIfCancellationRequested();
        cancellation.ThrowIfCancellationRequested();
        while (count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cancellation.ThrowIfCancellationRequested();
            int available = LoadWindow(offset);
            int length = (int)Math.Min(Math.Min(available, CopyChunkSize), count);
            int start = (int)(offset - windowStart);
            destination.Write(window.Span.Slice(start, length));
            offset += length;
            count -= length;
        }
    }

    public string ReadToken()
    {
        SkipTrivia();
        int first = Peek();
        if (first < 0)
            throw Malformed("Expected a PDF token");
        if (!IsDelimiter(first))
            return ReadWord();
        Advance();
        if ((first == '<' || first == '>') && Peek() == first)
        {
            Advance();
            return first == '<' ? "<<" : ">>";
        }
        return ((char)first).ToString();
    }

    public long ReadInteger()
    {
        string token = ReadToken();
        if (TryParseInteger(token, out long value))
            return value;
        throw Malformed("Expected an integer");
    }

    public bool TryReadKeyword(string keyword)
    {
        long start = position;
        SkipTrivia();
        if (MatchKeywordHere(keyword))
            return true;
        position = start;
        return false;
    }

    public void RequireKeyword(string keyword)
    {
        if (!TryReadKeyword(keyword))
            throw Malformed($"Expected {keyword}");
    }

    // Reading permits horizontal padding. PDF/A-3 checks the original version line separately.
    internal long ReadHeaderEnd()
    {
        Position = 8;
        while (Peek() is ' ' or '\t') Advance();
        int eol = Next();
        if (eol is not ('\r' or '\n')) throw Malformed("Invalid PDF header");
        if (eol == '\r' && Peek() == '\n') Advance();
        return position;
    }

    internal bool HasBinaryMarker(long secondLine, bool strict)
    {
        Position = secondLine;
        if (Next() != '%') return false;
        int binary = 0, ch;
        while ((ch = Next()) >= 0 && ch is not ('\r' or '\n'))
        {
            if (ch >= 128)
            {
                if (++binary == 4) return true;
            }
            else if (strict) return false;
        }
        return false;
    }

    // Offset padding may contain PDF whitespace only. SkipTrivia would also consume comments.
    internal long SkipWhitespace(long offset)
    {
        Position = offset;
        while (IsWhitespace(Peek())) Advance();
        return position;
    }

    public PdfIndirect ReadIndirect(long offset, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null)
    {
        Position = offset;
        if (!CanStartInteger(Peek()))
            throw Malformed("Object offset does not point to an object header");
        long number = ReadInteger();
        long afterNumber = position;
        if (invalidSpacing is not null) SkipTrivia();
        long generationStart = position;
        long generation = ReadInteger();
        var reference = MakeReference(number, generation);
        long afterGeneration = position;
        const string startKeyword = "obj";
        RequireKeyword(startKeyword);
        // ISO 19005-3, 6.1.9. Measure the physical tokens after any xref padding. Compressed
        // objects have no such delimiters. Leave the ordinary PDF grammar unchanged.
        if (invalidSpacing is not null && (generationStart != afterNumber + 1 || position != afterGeneration + 1 + startKeyword.Length ||
            Peek() is not ('\r' or '\n') || !PrecededByEol(offset)))
            invalidSpacing[reference.Number] = PdfA3Delimiter.Object;
        var value = ReadValue();
        if (value is PdfDictionary && TryReadKeyword("stream"))
        {
            if (Peek() == '\r')
                Advance();
            if (Next() != '\n')
                throw Malformed("Expected line feed after stream keyword");
            return new PdfIndirect(reference, value, position);
        }
        if (!ReadEndObject(invalidSpacing is not null)) invalidSpacing?[reference.Number] = PdfA3Delimiter.Object;
        return new PdfIndirect(reference, value, null);
    }

    private bool PrecededByEol(long offset)
    {
        long saved = position;
        Position = offset - 1;
        int previous = Next();
        position = saved;
        return previous is '\r' or '\n';
    }

    private bool ReadEndObject(bool checkSpacing)
    {
        const string endKeyword = "endobj";
        RequireKeyword(endKeyword);
        return !checkSpacing || (Peek() is '\r' or '\n' && PrecededByEol(position - endKeyword.Length));
    }

    public PdfA3Delimiter? VerifyStreamEnd(long offset, long encodedLength, bool checkSpacing = false)
    {
        CheckRange(offset, encodedLength);
        long saved = position;
        try
        {
            position = offset + encodedLength;
            if (Peek() == '\r')
            {
                Advance();
                if (Peek() == '\n')
                    Advance();
            }
            else if (Peek() == '\n')
            {
                Advance();
            }
            // PDF/A-3 requires an EOL outside /Length, even for an empty stream. The
            // last data byte can itself be CR or LF and remains part of the payload.
            bool hasEol = position > offset + encodedLength;
            if (!MatchKeywordHere("endstream"))
                throw Malformed("Stream length does not lead to endstream");
            if (!ReadEndObject(checkSpacing)) return PdfA3Delimiter.Object;
            return checkSpacing && !hasEol ? PdfA3Delimiter.Stream : null;
        }
        finally
        {
            position = saved;
        }
    }

    public PdfValue ReadValue()
    {
        int remaining = MaxValueCount;
        objectEndLimit = position + Math.Min(MaxObjectSyntaxLength, Length - position);
        try
        {
            var value = ReadValue(0, ref remaining);
            if (position > objectEndLimit)
                throw Limit("PDF object exceeds the syntax byte limit");
            return value;
        }
        finally
        {
            objectEndLimit = long.MaxValue;
        }
    }

    private PdfValue ReadValue(int depth, ref int remaining)
    {
        cancellation.ThrowIfCancellationRequested();
        if (depth > MaxDepth || --remaining < 0)
            throw Limit("PDF object exceeds the depth or item limit");
        ChargeWorkItem();
        SkipTrivia();
        int first = Peek();
        switch (first)
        {
            case '/':
                Advance();
                return new PdfName(ReadName());
            case '(':
                Advance();
                return new PdfString(ReadLiteralString());
            case '<':
                Advance();
                if (Peek() != '<')
                    return new PdfString(ReadHexString());
                Advance();
                var entries = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
                while (true)
                {
                    SkipTrivia();
                    if (Peek() == '>')
                    {
                        Advance();
                        if (Next() != '>')
                            throw Malformed("Expected dictionary end");
                        return new PdfDictionary(entries);
                    }
                    if (Next() != '/')
                        throw Malformed("Expected a dictionary key");
                    string key = ReadName();
                    var value = ReadValue(depth + 1, ref remaining);
                    if (!entries.TryAdd(key, value))
                        throw Malformed("Duplicate dictionary key");
                }
            case '[':
                Advance();
                var items = new List<PdfValue>();
                while (true)
                {
                    SkipTrivia();
                    if (Peek() == ']')
                    {
                        Advance();
                        return new PdfArray(items);
                    }
                    items.Add(ReadValue(depth + 1, ref remaining));
                }
            default:
                return ReadScalar();
        }
    }

    private PdfValue ReadScalar()
    {
        string word = ReadToken();
        switch (word)
        {
            case "true": return new PdfBoolean(true);
            case "false": return new PdfBoolean(false);
            case "null": return new PdfNull();
        }
        if (TryParseInteger(word, out long number))
        {
            long saved = position;
            SkipTrivia();
            if (CanStartInteger(Peek()) && TryParseInteger(ReadWord(), out long generation)
                && TryReadKeyword("R"))
                return MakeReference(number, generation);
            position = saved;
            return new PdfInteger(number);
        }
        if (word.Contains('.')
            && double.TryParse(word, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double real) && double.IsFinite(real))
            return new PdfReal(real) { Lexeme = word };
        throw Malformed("Invalid PDF value");
    }

    private PdfRef MakeReference(long number, long generation)
    {
        if (number is <= 0 or > int.MaxValue || generation is < 0 or > 65_535)
            throw Malformed("Invalid indirect object identifier");
        return new PdfRef((int)number, (int)generation);
    }

    private static bool TryParseInteger(string word, out long number) =>
        long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);

    private static bool CanStartInteger(int value) => value is >= '0' and <= '9' or '+' or '-';

    private string ReadName()
    {
        string raw = ReadWord();
        int escape = raw.IndexOf('#');
        if (escape < 0)
            return raw;
        var decoded = new StringBuilder(raw.Length);
        decoded.Append(raw.AsSpan(0, escape));
        for (int i = escape; i < raw.Length; i++)
        {
            if (raw[i] != '#')
            {
                decoded.Append(raw[i]);
                continue;
            }
            if (i + 2 >= raw.Length)
                throw Malformed("Incomplete escape in PDF name");
            int high = HexValue(raw[++i]);
            int low = HexValue(raw[++i]);
            if (high < 0 || low < 0 || (high == 0 && low == 0))
                throw Malformed("Invalid escape in PDF name");
            decoded.Append((char)((high << 4) | low));
        }
        return decoded.ToString();
    }

    private byte[] ReadHexString()
    {
        using var data = new MemoryStream();
        int high = -1;
        while (true)
        {
            int next = Next();
            if (next == '>')
            {
                if (high >= 0)
                    AppendByte(data, high << 4);
                return data.ToArray();
            }
            if (IsWhitespace(next))
                continue;
            int digit = HexValue(next);
            if (digit < 0)
                throw Malformed("Invalid or unterminated hexadecimal string");
            if (high < 0)
                high = digit;
            else
            {
                AppendByte(data, (high << 4) | digit);
                high = -1;
            }
        }
    }

    private byte[] ReadLiteralString()
    {
        using var data = new MemoryStream();
        int depth = 1;
        while (true)
        {
            int next = Next();
            switch (next)
            {
                case -1:
                    throw Malformed("Unterminated literal string");
                case '(':
                    if (++depth > MaxDepth)
                        throw Limit("Literal string exceeds the nesting limit");
                    break;
                case ')':
                    if (--depth == 0)
                        return data.ToArray();
                    break;
                case '\r':
                    if (Peek() == '\n')
                        Advance();
                    next = '\n';
                    break;
                case '\\':
                    next = Next();
                    if (next < 0)
                        throw Malformed("Unterminated escape in literal string");
                    if (next is '\n' or '\r')
                    {
                        if (next == '\r' && Peek() == '\n')
                            Advance();
                        continue;
                    }
                    if (next is >= '0' and <= '7')
                    {
                        next -= '0';
                        for (int i = 1; i < 3 && Peek() is >= '0' and <= '7'; i++)
                            next = (next << 3) | (Next() - '0');
                        next &= 255;
                    }
                    else
                    {
                        next = next switch
                        {
                            'n' => '\n', 'r' => '\r', 't' => '\t',
                            'b' => '\b', 'f' => '\f', _ => next
                        };
                    }
                    break;
            }
            AppendByte(data, next);
        }
    }

    private void AppendByte(MemoryStream data, int value)
    {
        if (data.Length >= MaxStringLength)
            throw Limit("PDF string exceeds the size limit");
        data.WriteByte((byte)value);
    }

    private static int HexValue(int ch) => ch switch
    {
        >= '0' and <= '9' => ch - '0',
        >= 'a' and <= 'f' => ch - 'a' + 10,
        >= 'A' and <= 'F' => ch - 'A' + 10,
        _ => -1
    };

    private string ReadWord()
    {
        long start = position;
        int ch;
        while ((ch = Peek()) >= 0 && !IsWhitespace(ch) && !IsDelimiter(ch))
        {
            if (position - start == MaxTokenLength)
                throw Limit("PDF token exceeds the size limit");
            Advance();
        }
        int length = (int)(position - start);
        if (length == 0)
            return string.Empty;
        if (start >= windowStart && position - windowStart <= windowLength)
            return Encoding.Latin1.GetString(window.Span.Slice((int)(start - windowStart), length));
        return Encoding.Latin1.GetString(ReadBytes(start, length));
    }

    private bool MatchKeywordHere(string keyword)
    {
        foreach (char ch in keyword)
            if (Next() != ch)
                return false;
        int next = Peek();
        return next < 0 || IsWhitespace(next) || IsDelimiter(next);
    }

    private void SkipTrivia()
    {
        int ch;
        while ((ch = Peek()) >= 0)
        {
            if (IsWhitespace(ch))
                Advance();
            else if (ch == '%')
                while ((ch = Next()) >= 0 && ch is not ('\n' or '\r')) { }
            else
                return;
        }
    }

    internal static bool IsWhitespace(int ch) => ch is 0 or 9 or 10 or 12 or 13 or 32;
    private static bool IsDelimiter(int ch) => ch is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';
    internal static bool IsTokenBoundary(byte before, byte after) =>
        IsWhitespace(before) || IsDelimiter(before) || IsWhitespace(after) || IsDelimiter(after);

    private int Next()
    {
        int value = Peek();
        if (value >= 0)
            Advance();
        return value;
    }

    // A speculative parse pays for each inspected token even when it rewinds.
    // Positional copying of attachment payload bytes has its own extraction limit.
    private void Advance()
    {
        if (budget.SyntaxBytes == 0)
            throw Exhausted("Operation exceeds the total syntax byte limit");
        budget.SyntaxBytes--;
        position++;
        if ((position & 8191) == 0)
            cancellation.ThrowIfCancellationRequested();
    }

    private int Peek()
    {
        if (position > objectEndLimit)
            throw Limit("PDF object exceeds the syntax byte limit");
        if (position == Length)
            return -1;
        long index = position - windowStart;
        if (index < 0 || index >= windowLength)
        {
            LoadWindow(position);
            index = 0;
        }
        return window.Span[(int)index];
    }

    private int LoadWindow(long offset)
    {
        long index = offset - windowStart;
        if (index >= 0 && index < windowLength)
            return windowLength - (int)index;
        cancellation.ThrowIfCancellationRequested();
        if (input == null || refillBuffer == null) throw Malformed("Offset outside the available syntax window", offset);
        input.Position = offset;
        windowStart = offset;
        windowLength = input.Read(refillBuffer, 0, (int)Math.Min(refillBuffer.Length, Length - offset));
        if (windowLength == 0)
            throw Malformed("Unexpected end of PDF source", offset);
        return windowLength;
    }

    private void CheckRange(long offset, long count)
    {
        if (offset < (input == null ? windowStart : 0) || count < 0 || offset > Length || count > Length - offset)
            throw Malformed("Byte range outside the PDF source", offset);
    }

    private PdfException Malformed(string detail, long? offset = null) =>
        new(PdfErrorCode.MalformedPdf, $"{detail} at byte {offset ?? position}.");

    private PdfException Exhausted(string detail)
    {
        budget.Exhausted = true;
        return Limit(detail);
    }

    private PdfException Limit(string detail) =>
        new(PdfErrorCode.LimitExceeded, $"{detail} at byte {position}.");
}
