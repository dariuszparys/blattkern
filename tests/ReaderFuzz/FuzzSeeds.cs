using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

/// <summary>A Flate stream with a direct /Length, which a mutation can decode, change and store again.</summary>
internal sealed record SeedStream(int LengthStart, int LengthEnd, int DataStart, int DataEnd, byte[] Plain);

internal sealed class FuzzSeed
{
    internal FuzzSeed(string name, byte[] bytes)
    {
        (Name, Bytes) = (name, bytes);
        var syntax = new List<int>(bytes.Length);
        var streams = new List<SeedStream>();
        int position = 0;
        while (position < bytes.Length)
        {
            int keyword = bytes.AsSpan(position).IndexOf("stream"u8);
            int end = keyword < 0 ? bytes.Length : position + keyword + 6;
            bool isStream = keyword >= 0 && (keyword == 0 || bytes[position + keyword - 1] != 'd') &&
                            end < bytes.Length && bytes[end] is 10 or 13;
            for (int i = position; i < end; i++) syntax.Add(i);
            position = end;
            if (!isStream) continue;
            int data = bytes[end] == 13 && end + 1 < bytes.Length && bytes[end + 1] == 10 ? end + 2 : end + 1;
            int close = data >= bytes.Length ? -1 : bytes.AsSpan(data).IndexOf("endstream"u8);
            if (close < 0) continue;
            if (Recodable(bytes, end - 6, data, data + close) is { } stream) streams.Add(stream);
            position = data + close;
        }
        SyntaxOffsets = [.. syntax];
        Streams = [.. streams];
        int pointer = bytes.AsSpan().LastIndexOf("startxref"u8);
        ClassicXref = pointer >= 0 && FuzzMutator.ReadNumber(bytes, pointer + 9, out _, out _) is long offset &&
                      offset + 4 <= bytes.Length && bytes.AsSpan((int)offset, 4).SequenceEqual("xref"u8);
    }

    internal string Name { get; }
    internal byte[] Bytes { get; }
    /// <summary>Offsets outside stream data, where a change reaches the object parser.</summary>
    internal int[] SyntaxOffsets { get; }
    internal SeedStream[] Streams { get; }
    /// <summary>True when the final cross-reference section is a table whose offsets a mutation can adjust.</summary>
    internal bool ClassicXref { get; }

    private static SeedStream? Recodable(byte[] bytes, int keyword, int data, int approximateEnd)
    {
        int dictionary = bytes.AsSpan(0, keyword).LastIndexOf("obj"u8);
        if (dictionary < 0) return null;
        string header = Encoding.Latin1.GetString(bytes, dictionary, keyword - dictionary);
        string[] filter = header.Split("/Filter");
        if (header.Contains("/DecodeParms") || filter.Length != 2) return null;
        string name = filter[1].TrimStart();
        if (name.StartsWith('[')) name = name.Contains(']') ? name[1..name.IndexOf(']')].Trim() + " " : "";
        if (!name.StartsWith("/FlateDecode") || (name.Length > 12 && name[12] is not (' ' or '\r' or '\n' or '/' or '>'))) return null;
        int key = header.LastIndexOf("/Length", StringComparison.Ordinal);
        if (key < 0 || key + 7 >= header.Length || char.IsLetterOrDigit(header[key + 7])) return null;
        if (FuzzMutator.ReadNumber(bytes, dictionary + key + 7, out int start, out int end) is not long length) return null;
        string after = header[(end - dictionary)..].TrimStart();
        if (after.Length > 0 && char.IsDigit(after[0])) return null; // an indirect length
        if (length > approximateEnd - data || data + length > bytes.Length) return null;
        try
        {
            using var inflate = new ZLibStream(new MemoryStream(bytes, data, (int)length), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            inflate.CopyTo(plain);
            return plain.Length is > 0 and <= 1 << 20 ? new SeedStream(start, end, data, data + (int)length, plain.ToArray()) : null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException) { return null; }
    }

    /// <summary>Every PDF below the fixtures directory up to the size cap, in ordinal path order, then the built-in seeds.</summary>
    internal static List<FuzzSeed> Load(string fixtures, int maximumBytes, out List<string> replayOnly)
    {
        var seeds = new List<FuzzSeed>();
        replayOnly = [];
        foreach (string path in Directory.EnumerateFiles(fixtures, "*.pdf", SearchOption.AllDirectories)
                     .Select(path => Path.GetRelativePath(fixtures, path).Replace('\\', '/'))
                     .Order(StringComparer.Ordinal))
        {
            string fullPath = Path.Combine(fixtures, path);
            if (new FileInfo(fullPath).Length <= maximumBytes)
                seeds.Add(new FuzzSeed(path, File.ReadAllBytes(fullPath)));
            else if (IsRegression(path))
                replayOnly.Add(path);
        }
        seeds.Add(new FuzzSeed("built-in/object-stream", ObjectStreamDocument()));
        seeds.Add(new FuzzSeed("built-in/filter-chains", FilterChainDocument()));
        seeds.Add(new FuzzSeed("built-in/empty-password", EmptyPasswordDocument()));
        return seeds;
    }

    internal static bool IsRegression(string name) => name.StartsWith("fuzz/regressions/", StringComparison.Ordinal);

    internal static string Digest(IReadOnlyList<FuzzSeed> seeds)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var seed in seeds)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(seed.Name + "\n"));
            hash.AppendData(SHA256.HashData(seed.Bytes));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// An uncompressed object stream and xref stream, so that single-byte changes reach both decoders.
    /// The attachment is registered in the name tree and the catalog AF array.
    /// </summary>
    private static byte[] ObjectStreamDocument()
    {
        (int Number, string Body)[] compressed =
        [
            (1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 4 0 R >> /AF [5 0 R] >>"),
            (2, "<< /Type /Pages /Count 1 /Kids [3 0 R] >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 8 0 R /Resources << /Font << /F1 9 0 R >> >> >>"),
            (4, "<< /Names [(seed.txt) 5 0 R] >>"),
            (5, "<< /Type /Filespec /F (seed.txt) /UF (seed.txt) /AFRelationship /Data /EF << /F 6 0 R >> >>"),
            (9, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        ];
        var index = new StringBuilder();
        var bodies = new StringBuilder();
        foreach (var (number, body) in compressed)
        {
            index.Append(number).Append(' ').Append(bodies.Length).Append(' ');
            bodies.Append(body).Append('\n');
        }
        string objectStream = $"<< /Type /ObjStm /N {compressed.Length} /First {index.Length} /Length {index.Length + bodies.Length} >>\n" +
                              $"stream\n{index}{bodies}\nendstream";

        using var output = new MemoryStream();
        var offsets = new Dictionary<int, long>();
        void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
        void Object(int number, string body)
        {
            offsets[number] = output.Position;
            Write($"{number} 0 obj\n{body}\nendobj\n");
        }
        Write("%PDF-1.7\n%âãÏÓ\n");
        Object(6, "<< /Type /EmbeddedFile /Subtype /text#2Fplain /Filter /ASCIIHexDecode /Length 11 >>\nstream\n66757a7a0a>\nendstream");
        Object(7, objectStream);
        Object(8, TestPdfFile.Stream("BT /F1 12 Tf 20 100 Td (Fuzz seed) Tj ET"));
        offsets[10] = output.Position;
        var rows = new byte[11 * 4];
        rows[3] = 255; // object zero stays free
        for (int number = 1; number <= 10; number++)
        {
            int slot = Array.FindIndex(compressed, entry => entry.Number == number);
            var row = rows.AsSpan(number * 4, 4);
            (row[0], row[1], row[2], row[3]) = slot >= 0
                ? ((byte)2, (byte)0, (byte)7, (byte)slot)
                : ((byte)1, (byte)(offsets[number] >> 8), (byte)offsets[number], (byte)0);
        }
        Write($"10 0 obj\n<< /Type /XRef /Size 11 /Root 1 0 R /W [1 2 1] /Length {rows.Length} >>\nstream\n");
        output.Write(rows);
        Write($"\nendstream\nendobj\nstartxref\n{offsets[10]}\n%%EOF\n");
        return output.ToArray();
    }

    /// <summary>Three attachments covering the ASCIIHex, Flate, ASCII85 and LZW decoders.</summary>
    private static byte[] FilterChainDocument()
    {
        static string File(string filter, string data) =>
            $"<< /Type /EmbeddedFile /Filter {filter} /Length {data.Length} >>\nstream\n{data}\nendstream";
        static string Specification(string name, int stream) =>
            $"<< /Type /Filespec /F ({name}) /EF << /F {stream} 0 R >> >>";
        return TestPdfFile.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a) 3 0 R (b) 5 0 R (c) 7 0 R] >> >> >>",
            "<< /Type /Pages /Count 0 /Kids [] >>",
            Specification("armored-flate.bin", 4), File("[/AHx /Fl]", "789c6b60f80f0002820180>"),
            Specification("ascii85.bin", 6), File("/ASCII85Decode", "z s+#S!\nb5M~>"),
            Specification("lzw.bin", 8), File("/LZWDecode", Encoding.Latin1.GetString(Convert.FromHexString("800B6050220C0C8501"))),
        ], version: "1.7");
    }

    /// <summary>The AESV3 vector from the reader checks: an empty user password and one encrypted attachment.</summary>
    private static byte[] EmptyPasswordDocument()
    {
        const string encryption = """
            << /Filter /Standard /V 5 /R 6 /Length 256 /P -1028
            /CF << /StdCF << /AuthEvent /DocOpen /CFM /AESV3 /Length 32 >> >> /StmF /StdCF /StrF /StdCF
            /O <05e9933e8800125d8bdaa216ed10cfb5190e05db411de993f5c70e9d2f2d34b9c0c2c66a3b9d682eba3007d50154e717>
            /OE <fe7c7208a301f12d998074a66aea1563d173031b27bbd827613787290f622ee9>
            /U <c3987524b760d35c9ea16f730c8d606707b0747e19b8c116919813d112465f687828003c91c2b905880f03977cbe7c67>
            /UE <2589af16880fd1e1c7aa7a29dfbd078c005be74f350a2ed4e04b1681d4cda036>
            /Perms <4717b0a7861e9ce3b7efea3ee69b227b> >>
            """;
        const string filename = "ba888bb1c35fcbff515d1dd6ffba328f05df448fb9ae3b689bcd69c54865cc44";
        string stream = Encoding.Latin1.GetString(Convert.FromHexString("1c9535be2674ff55d39a6845a9ee3c027ba9538890380447d2b72921bff64e5f"));
        return TestPdfFile.Build(
        [
            "<< /Type /Catalog /AF [2 0 R] >>",
            $"<< /Type /Filespec /UF <{filename}> /EF << /UF 3 0 R >> >>",
            $"<< /Type /EmbeddedFile /Length 32 >>\nstream\n{stream}\nendstream",
            encryption.ReplaceLineEndings("\n"),
        ], "/Encrypt 4 0 R /ID [<11223344><11223344>]", "1.7");
    }
}
