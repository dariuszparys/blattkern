using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>Replaces <c>Removed</c> bytes at <c>Start</c> of the unchanged input with <c>Replacement</c>.</summary>
internal readonly record struct Edit(int Start, int Removed, byte[] Replacement)
{
    internal int Delta => Replacement.Length - Removed;
}

/// <summary>
/// Derives one input from (run seed, case index). Most edits keep the file length, because a shifted byte
/// offset stops the reader at the cross-reference table. Length-changing edits usually get the table's
/// offsets adjusted, and Flate streams are decoded, changed and stored again, so that cases reach the
/// object, stream, name-tree and page-content parsers.
/// </summary>
internal static class FuzzMutator
{
    private static readonly byte[][] Names = Words(
        "/Length /Filter /FlateDecode /ASCIIHexDecode /ASCII85Decode /LZWDecode /RunLengthDecode /DecodeParms /Predictor " +
        "/Columns /Colors /BitsPerComponent /EarlyChange /Type /XRef /ObjStm /N /First /Extends /W /Index /Size /Prev " +
        "/XRefStm /Root /Info /ID /Encrypt /Names /EmbeddedFiles /Kids /Limits /AF /EF /F /UF /Filespec /EmbeddedFile " +
        "/Params /Subtype /AFRelationship /Pages /Page /Count /Parent /Contents /Resources /Font /XObject /ToUnicode " +
        "/Encoding /Identity-H /DescendantFonts /Widths /FirstChar /LastChar /BaseFont /Type0 /Type1 /Type3 /TrueType " +
        "/CIDFontType2 /DW /MediaBox /CropBox /Rotate /Metadata /AcroForm /Fields /FT /Sig /V /Perms /DocMDP /OpenAction " +
        "/AA /Annots /Version /Linearized /Differences /CharProcs /FontDescriptor /FontFile2 /Length1 /Form /Image " +
        "/Matrix /BBox /ExtGState /ColorSpace /OutputIntents /Standard /StmF /StrF /CF /AESV3 /R /P /O /U /OE /UE " +
        "/Catalog /Title /Producer /CreationDate /Fl /AHx /A85 /LZW /Identity /WinAnsiEncoding /MacRomanEncoding /S /A " +
        "/Annot /FileAttachment /FS /Rect /Subj");

    private static readonly byte[][] Tokens =
    [
        .. Names,
        .. Words("obj endobj stream endstream xref trailer startxref %%EOF null true false R << >> [ ] ( ) < > { } " +
                 "0 1 -1 255 256 65535 65536 2147483647 2147483648 4294967295 4294967296 9223372036854775807 " +
                 "9223372036854775808 99999999999999999999 0.5 -0.0 1e9 . - + # #00 \\ % BT ET Tf Tj TJ Td TD Tm cm q Q Do " +
                 "BI ID EI ' \" T* Tz Tc Tw TL Tr Ts beginbfchar endbfchar beginbfrange endbfrange begincodespacerange " +
                 "endcodespacerange <0000> <FFFF> <feff> <> 0000000000 65535 f n"),
        "0 R"u8.ToArray(), "1 0 R"u8.ToArray(), "0 0 obj"u8.ToArray(), "\r\n"u8.ToArray(), "\n"u8.ToArray(), " "u8.ToArray(),
        [0], [0xff], [0xfe, 0xff], [0xef, 0xbb, 0xbf],
    ];

    private static readonly string[] SameWidthNumbers =
        ["0", "1", "2", "255", "256", "65535", "65536", "2147483647", "2147483648", "4294967295", "4294967296"];

    private static readonly string[] ResizedNumbers =
    [
        "0", "-1", "65536", "2147483647", "2147483648", "-2147483648", "4294967296", "9223372036854775807",
        "9223372036854775808", "18446744073709551616", "99999999999999999999999", "0.5", "1e5", "",
        "00000000000000000000000001",
    ];

    private static byte[][] Words(string words) => [.. words.Split(' ').Select(Encoding.ASCII.GetBytes)];

    internal static byte[] Create(IReadOnlyList<FuzzSeed> seeds, ulong runSeed, long caseIndex, out FuzzSeed seed)
    {
        var random = new FuzzRandom(runSeed, caseIndex);
        seed = random.Pick(seeds);
        int count = random.Next(100) switch { < 50 => 1, < 75 => 2, < 90 => 3, _ => 4 + random.Next(5) };
        var planned = new List<Edit>(count);
        for (int i = 0; i < count; i++)
        {
            bool recode = seed.Streams.Length > 0 && random.Chance(15);
            planned.Add(recode ? Recode(seed, random) : Plan(seed.Bytes, Position(seed, random), random, seeds));
        }

        var data = Apply(seed.Bytes, planned, out var applied);
        if (seed.ClassicXref && applied.Exists(edit => edit.Delta != 0) && random.Chance(75)) AdjustOffsets(data, applied);
        return data.ToArray();
    }

    /// <summary>Applies non-overlapping edits from the end of the input, so earlier offsets stay valid.</summary>
    private static List<byte> Apply(byte[] bytes, List<Edit> planned, out List<Edit> applied)
    {
        var data = new List<byte>(bytes.Length + 256);
        data.AddRange(bytes);
        applied = [];
        int limit = int.MaxValue;
        foreach (var edit in planned.Select((edit, order) => (edit, order)).OrderByDescending(item => item.edit.Start)
                     .ThenBy(item => item.order).Select(item => item.edit))
        {
            if (edit.Start + edit.Removed > limit) continue;
            data.RemoveRange(edit.Start, edit.Removed);
            data.InsertRange(edit.Start, edit.Replacement);
            applied.Add(edit);
            limit = edit.Start;
        }
        return data;
    }

    private static int Position(FuzzSeed seed, FuzzRandom random) =>
        seed.SyntaxOffsets.Length > 0 && random.Chance(80)
            ? seed.SyntaxOffsets[random.Next(seed.SyntaxOffsets.Length)]
            : random.Next(seed.Bytes.Length);

    private static Edit Plan(byte[] bytes, int position, FuzzRandom random, IReadOnlyList<FuzzSeed>? seeds)
    {
        int remaining = bytes.Length - position;
        int roll = random.Next(85);
        if (roll == 84 && seeds is not null)
        {
            byte[] other = random.Pick(seeds).Bytes;
            return new Edit(position, remaining, other[random.Next(other.Length)..]);
        }
        if (roll >= 82)
        {
            int cut = bytes.Length - 1 - random.Next(Math.Max(1, bytes.Length / 4));
            return new Edit(cut, bytes.Length - cut, []);
        }
        switch (roll)
        {
            case < 12: return new Edit(position, 1, [(byte)(bytes[position] ^ (1 << random.Next(8)))]);
            case < 22: return new Edit(position, 1, [random.Pick(Tokens)[0]]);
            case < 36: return Number(bytes, position, random, sameWidth: true);
            case < 44: return Number(bytes, position, random, sameWidth: false);
            case < 56: return Name(bytes, position, random);
            case < 64:
            {
                byte[] token = random.Pick(Tokens);
                int length = Math.Min(token.Length, remaining);
                return new Edit(position, length, token[..length]);
            }
            case < 70:
            {
                int length = Math.Min(1 + random.Next(32), remaining);
                int source = random.Next(bytes.Length - length + 1);
                return new Edit(position, length, bytes[source..(source + length)]);
            }
            case < 75: return new Edit(position, Math.Min(1 + random.Next(64), remaining), []);
            case < 79:
            {
                if (random.Chance(60)) return new Edit(position, 0, random.Pick(Tokens));
                var noise = new byte[1 + random.Next(16)];
                for (int i = 0; i < noise.Length; i++) noise[i] = (byte)random.Next(256);
                return new Edit(position, 0, noise);
            }
            default:
            {
                int length = Math.Min(1 + random.Next(64), remaining);
                return new Edit(position, 0, bytes[position..(position + length)]);
            }
        }
    }

    private static Edit Number(byte[] bytes, int position, FuzzRandom random, bool sameWidth)
    {
        int start = position;
        while (start < bytes.Length && start < position + 200 && !IsDigit(bytes[start])) start++;
        if (start >= bytes.Length || !IsDigit(bytes[start]))
            return new Edit(position, 1, [(byte)(bytes[position] ^ (1 << random.Next(8)))]);
        while (start > 0 && IsDigit(bytes[start - 1])) start--;
        int end = start;
        while (end < bytes.Length && IsDigit(bytes[end])) end++;
        int width = end - start;
        if (!sameWidth) return new Edit(start, width, Encoding.ASCII.GetBytes(random.Pick(ResizedNumbers)));

        var digits = new byte[width];
        bytes.AsSpan(start, width).CopyTo(digits);
        switch (random.Next(6))
        {
            case 0: digits.AsSpan().Fill((byte)'0'); break;
            case 1: digits.AsSpan().Fill((byte)'9'); break;
            case 2:
                for (int i = width - 1; i >= 0 && digits[i]++ == '9'; i--) digits[i] = (byte)'0';
                break;
            case 3:
                for (int i = width - 1; i >= 0 && digits[i]-- == '0'; i--) digits[i] = (byte)'9';
                break;
            case 4:
                for (int i = 0; i < width; i++) digits[i] = (byte)('0' + random.Next(10));
                break;
            default:
                string value = random.Pick(SameWidthNumbers).PadLeft(width, '0');
                Encoding.ASCII.GetBytes(value.AsSpan(value.Length - width), digits);
                break;
        }
        return new Edit(start, width, digits);
    }

    private static Edit Name(byte[] bytes, int position, FuzzRandom random)
    {
        int start = position;
        while (start < bytes.Length && start < position + 200 && bytes[start] != '/') start++;
        if (start >= bytes.Length || bytes[start] != '/')
        {
            byte[] token = random.Pick(Tokens);
            int length = Math.Min(token.Length, bytes.Length - position);
            return new Edit(position, length, token[..length]);
        }
        int end = start + 1;
        while (end < bytes.Length && !IsDelimiter(bytes[end])) end++;
        int width = end - start;
        // Prefer a name of the same length, which keeps every later offset valid.
        byte[] replacement = random.Pick(Names);
        for (int attempt = 0; attempt < 8 && replacement.Length != width; attempt++) replacement = random.Pick(Names);
        return new Edit(start, width, replacement);
    }

    /// <summary>Changes the decoded bytes of a Flate stream and stores them again with a matching /Length.</summary>
    private static Edit Recode(FuzzSeed seed, FuzzRandom random)
    {
        var stream = random.Pick(seed.Streams);
        var planned = new List<Edit>();
        for (int i = 1 + random.Next(3); i > 0; i--)
            planned.Add(Plan(stream.Plain, random.Next(stream.Plain.Length), random, seeds: null));
        byte[] encoded = StoreZlib(CollectionsMarshal.AsSpan(Apply(stream.Plain, planned, out _)));
        byte[] length = Encoding.ASCII.GetBytes(encoded.Length.ToString(CultureInfo.InvariantCulture));
        return new Edit(stream.LengthStart, stream.DataEnd - stream.LengthStart,
            [.. length, .. seed.Bytes.AsSpan(stream.LengthEnd, stream.DataStart - stream.LengthEnd), .. encoded]);
    }

    /// <summary>A zlib container of stored blocks. Its bytes do not depend on a compression library version.</summary>
    internal static byte[] StoreZlib(ReadOnlySpan<byte> plain)
    {
        var output = new List<byte>(plain.Length + 16) { 0x78, 0x01 };
        int offset = 0;
        do
        {
            int length = Math.Min(65535, plain.Length - offset);
            output.Add((byte)(offset + length == plain.Length ? 1 : 0));
            output.AddRange([(byte)length, (byte)(length >> 8), (byte)~length, (byte)(~length >> 8)]);
            output.AddRange(plain.Slice(offset, length));
            offset += length;
        } while (offset < plain.Length);
        uint a = 1, b = 0;
        foreach (byte value in plain)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        output.AddRange([(byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a]);
        return [.. output];
    }

    /// <summary>Moves classic xref offsets and the startxref pointer by the bytes inserted or removed before them.</summary>
    private static void AdjustOffsets(List<byte> data, List<Edit> applied)
    {
        long Moved(long offset)
        {
            long moved = offset;
            foreach (var edit in applied)
                if (edit.Start <= offset) moved += edit.Delta;
            return moved;
        }

        var bytes = CollectionsMarshal.AsSpan(data);
        for (int i = 0; i + 18 <= bytes.Length; i++)
        {
            if (bytes[i + 17] != 'n' || bytes[i + 10] != ' ' || bytes[i + 16] != ' ' ||
                bytes.Slice(i, 10).IndexOfAnyExceptInRange((byte)'0', (byte)'9') >= 0)
                continue;
            long moved = Moved(long.Parse(bytes.Slice(i, 10), CultureInfo.InvariantCulture));
            if (moved is >= 0 and <= 9_999_999_999)
                Encoding.ASCII.GetBytes(moved.ToString("D10", CultureInfo.InvariantCulture), bytes.Slice(i, 10));
            i += 17;
        }

        int pointer = bytes.LastIndexOf("startxref"u8);
        if (pointer < 0 || ReadNumber(bytes, pointer + 9, out int start, out int end) is not long offset) return;
        long target = Moved(offset);
        if (target < 0) return;
        data.RemoveRange(start, end - start);
        data.InsertRange(start, Encoding.ASCII.GetBytes(target.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Reads an unsigned integer of up to 18 digits after optional white space.</summary>
    internal static long? ReadNumber(ReadOnlySpan<byte> bytes, int from, out int start, out int end)
    {
        start = from;
        while (start < bytes.Length && bytes[start] is (byte)' ' or 9 or 10 or 12 or 13) start++;
        end = start;
        long value = 0;
        while (end < bytes.Length && IsDigit(bytes[end]) && end - start < 18) value = value * 10 + bytes[end++] - '0';
        return end == start ? null : value;
    }

    private static bool IsDigit(byte value) => value is >= (byte)'0' and <= (byte)'9';

    private static bool IsDelimiter(byte value) =>
        value is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
            or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
}
