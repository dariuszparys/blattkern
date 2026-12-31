using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using Blattkern;

/// <summary>
/// Small files that crash, hang or exhaust the memory of another PDF library, rebuilt from the public descriptions in
/// https://github.com/zeug-it/zugferd-dotnet/issues (230, 235 to 239 and 243 to 246). Each one has a harmless twin
/// that opens, so a refusal comes from the pattern and not from a mistake in the file.
/// </summary>
internal static class HostileInputChecks
{
    // A refusal takes well under a second. A slow CI machine must not reach the limit, a hang must.
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(60);
    // The default of a Windows process and of many thread pools. Unbounded recursion ends the process.
    private const int StackBytes = 1 << 20;
    // One operation allocates about 300 MB here at most, when page contents grow up to their 64 MiB limit in a doubling
    // buffer. The patterns cost a reader without limits 0.9 to 3 GB.
    private const long AllocationLimit = 512L << 20;
    // Nothing may be decoded behind an invalid zlib header. The bomb itself would stay below the general limit.
    private const long BombAllocationLimit = 16L << 20;
    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>";

    private static readonly (string Name, Action<PdfDocument> Run)[] Operations =
    [
        ("ListAttachments", pdf => pdf.ListAttachments()),
        ("ReadAttachment", pdf => { foreach (var file in pdf.ListAttachments()) pdf.ReadAttachment(file.Handle); }),
        ("CopyAttachmentTo", pdf => { foreach (var file in pdf.ListAttachments()) pdf.CopyAttachmentTo(file.Handle, Stream.Null); }),
        ("ListFileSpecifications", pdf => pdf.ListFileSpecifications()),
        ("ReadEmbeddedFile", pdf => { foreach (var file in pdf.ListFileSpecifications()) pdf.ReadEmbeddedFile(file.Handle); }),
        ("ListPageAttachments", pdf => pdf.ListPageAttachments()),
        ("ListFigureAttachments", pdf => pdf.ListFigureAttachments()),
        ("TryCopyCatalogXmpTo", pdf => pdf.TryCopyCatalogXmpTo(Stream.Null)),
        ("ReadInformation", pdf => pdf.ReadInformation()),
        // A page reports its own error instead of failing the operation.
        ("ReadPageEvidence", pdf =>
        {
            foreach (var page in pdf.ReadPageEvidence())
                if (page.Error is { } code) throw new PdfException(code, page.ErrorMessage ?? "");
        }),
        ("InspectPdfA3Carrier", pdf => pdf.InspectPdfA3Carrier()),
        ("RepairPdfA3Carrier", pdf => pdf.RepairPdfA3Carrier(CarrierRepairChecks.All)),
        ("WriteWithAttachment", pdf => Append(pdf, new PdfWriteOptions())),
        ("WriteWithAttachment with conversion", pdf => Append(pdf,
            new PdfWriteOptions { Conversion = new("icc"u8.ToArray()), ReplacementXmp = "<xmp/>"u8.ToArray() })),
    ];

    private static readonly (Func<byte[], PdfDocument> Open, bool CanWrite)[] Openings =
    [
        (pdf => PdfDocument.Open(pdf), true),
        (pdf => PdfDocument.Open(new MemoryStream(pdf, writable: false)), true),
        (pdf => PdfDocument.OpenReadOnlyWithEmptyPassword(pdf), false),
    ];

    private static readonly string[] PayloadReads = ["ReadAttachment", "CopyAttachmentTo", "ReadEmbeddedFile"];

    internal static void Run()
    {
        DeeplyNestedArrays();
        DeeplyNestedPageTree();
        DecompressionBombWithInvalidZlibHeader();
        MissingZlibChecksum();
        UnterminatedHexStringAtTheEnd();
        UnfinishedNameAtTheEnd();
        ChainOfIndirectLengths();
        PreviousTablePointsToItself();
        EmptyCrossReferenceRecords();
        OverlappingStreams();
        CrossReferencesIntoOneLongComment();
        ObjectStreamOfEmptyArrays();
    }

    // Issue 230: 200,000 levels overflow the stack of a recursive array parser.
    private static void DeeplyNestedArrays()
    {
        static string Nested(int depth) => new string('[', depth) + new string(']', depth);
        static byte[] InCatalog(int depth) => Build([
            $"<< /Type /Catalog /Pages 2 0 R /Nested {Nested(depth)} >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page]);
        static byte[] InTrailer(int depth) => Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page], $"/Nested {Nested(depth)}");

        Accept(InCatalog(10));
        Accept(InTrailer(10));
        Refuse(InCatalog(200_000), PdfErrorCode.LimitExceeded, "depth or item limit",
            "ListAttachments", "WriteWithAttachment");
        Refuse(InTrailer(200_000), PdfErrorCode.LimitExceeded, "depth or item limit", "Open");
    }

    // Issue 235: about 2,700 levels overflow the stack of a recursive page tree walk.
    private static void DeeplyNestedPageTree()
    {
        static byte[] Tree(int levels) => Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            .. Enumerable.Range(3, levels - 1).Select(number =>
                $"<< /Type /Pages /Parent {number - 1} 0 R /Count 1 /Kids [{number + 1} 0 R] >>"),
            Page.Replace("/Parent 2 0 R", $"/Parent {levels + 1} 0 R")]);

        Accept(Tree(10));
        Refuse(Tree(3_000), PdfErrorCode.LimitExceeded, "Page tree exceeds",
            "ListPageAttachments", "ListFigureAttachments", "ReadPageEvidence", "InspectPdfA3Carrier", "WriteWithAttachment");
    }

    // Issue 236: a decoder that skips a broken zlib header can also skip its output limit.
    private static void DecompressionBombWithInvalidZlibHeader()
    {
        static byte[] File(byte[]? table) => XrefStreamFile(
            ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page],
            "/Size 5 /W [1 4 0] /Filter /FlateDecode", offsets => table ?? Compress(Rows(offsets)));

        byte[] bomb = Compress(new byte[300_000_000]);
        byte[] headerless = [0, 0, .. bomb[2..]];
        Accept(File(null));
        Refuse(BombAllocationLimit, File(headerless), PdfErrorCode.MalformedPdf, "Invalid FlateDecode data", "Open");
        Accept(WithAttachment("/Filter /FlateDecode", Compress("invoice"u8.ToArray())));
        Refuse(BombAllocationLimit, WithAttachment("/Filter /FlateDecode", headerless), PdfErrorCode.MalformedPdf,
            "Invalid FlateDecode data", PayloadReads);
        Refuse(WithAttachment("/Filter /FlateDecode", bomb), PdfErrorCode.LimitExceeded, "size limit", PayloadReads);
        Refuse(File(bomb), PdfErrorCode.MalformedPdf, "Excess cross-reference stream data", "Open");
    }

    // Only an attachment may lack its Adler-32. Every other stream without it counts as cut off.
    private static void MissingZlibChecksum()
    {
        static byte[] Table(int cut) => XrefStreamFile(
            ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page],
            "/Size 5 /W [1 4 0] /Filter /FlateDecode", offsets => Compress(Rows(offsets))[..^cut]);
        static byte[] Content(int cut)
        {
            byte[] content = Compress("q Q"u8.ToArray())[..^cut];
            return Build([
                "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
                Page.Replace("/Resources", "/Contents 4 0 R /Resources"),
                $"<< /Filter /FlateDecode /Length {content.Length} >>\nstream\n{Encoding.Latin1.GetString(content)}\nendstream"]);
        }

        const string message = "Truncated FlateDecode data";
        Accept(WithAttachment("/Filter /FlateDecode", Compress("invoice"u8.ToArray())[..^4]));
        Accept(Table(0));
        Refuse(Table(4), PdfErrorCode.MalformedPdf, message, "Open");
        Accept(Content(0));
        Refuse(Content(4), PdfErrorCode.MalformedPdf, message, "ReadPageEvidence", "InspectPdfA3Carrier");
        Accept(ObjectStreamFile("[] >>"));
        Refuse(ObjectStreamFile("[] >>", cut: 4), PdfErrorCode.MalformedPdf, message, "ListAttachments", "WriteWithAttachment");
    }

    // Issue 237: a loop that waits for '>' never sees the end of the data.
    private static void UnterminatedHexStringAtTheEnd() =>
        RefuseUnfinished("<4142> >>", "<4142", "hexadecimal string");

    // Issue 237, comment: the same loop while reading a name.
    private static void UnfinishedNameAtTheEnd() =>
        RefuseUnfinished("/Value >>", "/Val", "Expected a dictionary key");

    // The data can end in the file itself, in a decoded object stream and in page content.
    private static void RefuseUnfinished(string complete, string unfinished, string message)
    {
        static byte[] InContent(string value) => Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            Page.Replace("/Resources", "/Contents 4 0 R /Resources"), TestPdfFile.Stream("/Tag << /Extra " + value)]);

        byte[] file = ObjectStreamFile(complete);
        Accept(file);
        Accept(InContent(complete + " DP"));
        Refuse([.. file, .. Encoding.Latin1.GetBytes(unfinished)], PdfErrorCode.MalformedPdf, "EOF marker", "Open");
        Refuse(ObjectStreamFile(unfinished), PdfErrorCode.MalformedPdf, message, "ListAttachments", "WriteWithAttachment");
        Refuse(InContent(unfinished), PdfErrorCode.MalformedPdf, message, "ReadPageEvidence", "InspectPdfA3Carrier");
    }

    // Issue 238: every stream length is the next stream, so a reader that resolves it by reading that stream recurses.
    private static void ChainOfIndirectLengths()
    {
        static byte[] Chain(int streams) => Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            Page.Replace("/Resources", "/Contents 4 0 R /Resources"),
            .. Enumerable.Range(4, streams).Select(number => $"<< /Length {number + 1} 0 R >>\nstream\nq Q\nendstream"),
            "3"]);

        // The attachment is object 5. Its length is in the first object of the chain, object 6.
        static byte[] AttachmentChain(int streams) => WithAttachment("", "q Q"u8.ToArray(), "6 0 R", [
            .. Enumerable.Range(6, streams - 1).Select(number => $"<< /Length {number + 1} 0 R >>\nstream\nq Q\nendstream"),
            "3"]);

        Accept(Chain(1));
        Accept(AttachmentChain(1));
        Refuse(Chain(6_000), PdfErrorCode.MalformedPdf, "Invalid indirect stream parameter", "ReadPageEvidence", "InspectPdfA3Carrier");
        Refuse(AttachmentChain(6_000), PdfErrorCode.MalformedPdf, "Invalid indirect stream parameter", PayloadReads);
    }

    // Issue 239: following /Prev without remembering the visited sections never ends.
    private static void PreviousTablePointsToItself()
    {
        static byte[] File(string previous) => Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page], previous);

        string plain = Encoding.Latin1.GetString(File(""));
        Accept(File(""));
        Refuse(File($"/Prev {plain.IndexOf("xref\n", StringComparison.Ordinal)}"), PdfErrorCode.MalformedPdf,
            "Cycle in cross-reference sections", "Open");
    }

    // Issue 243: records without data let a file of 300 bytes declare two billion entries.
    private static void EmptyCrossReferenceRecords()
    {
        static byte[] File(string layout, bool rows) => XrefStreamFile(
            ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page],
            layout, offsets => rows ? Rows(offsets) : []);

        Accept(File("/Size 5 /W [1 4 0] /Index [0 5]", rows: true));
        foreach (int count in new[] { 50_000_000, int.MaxValue })
        {
            Refuse(File($"/Size {count} /W [0 0 0] /Index [0 {count}]", rows: false), PdfErrorCode.MalformedPdf,
                "empty record format", "Open");
            Refuse(File($"/Size {count} /W [1 4 0] /Index [0 {count}]", rows: false), PdfErrorCode.LimitExceeded,
                "Too many cross-reference entries", "Open");
        }
    }

    // Issue 244: 10,000 streams that all end at the last endstream add up to about 2.4 GB in a file of 800 KB.
    private static void OverlappingStreams()
    {
        Accept(Overlapping(1));
        Refuse(Overlapping(10_000), PdfErrorCode.LimitExceeded, "Combined page contents exceed",
            "ReadPageEvidence", "InspectPdfA3Carrier");
    }

    private static byte[] Overlapping(int streams)
    {
        const string end = "q Q";
        static string Header(int length) => FormattableString.Invariant($"<< /Length {length:D8} >>\nstream\n");
        // TestPdfFile.Build writes "N 0 obj\n" before and "\nendobj\n" after each object.
        var lengths = new int[streams];
        lengths[^1] = end.Length;
        for (int i = streams - 2; i >= 0; i--)
            lengths[i] = lengths[i + 1] + "\nendobj\n".Length + $"{i + 5} 0 obj\n".Length + Header(0).Length;
        return Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            Page.Replace("/Resources", $"/Contents [{string.Join(" ", Enumerable.Range(4, streams).Select(n => $"{n} 0 R"))}] /Resources"),
            .. lengths.Select((length, i) => Header(length) + (i == streams - 1 ? end + "\nendstream" : ""))]);
    }

    // Issue 245: skipping the same comment for every entry takes hours.
    private static void CrossReferencesIntoOneLongComment()
    {
        string comment = "%" + new string('x', 50_000);
        byte[] File(int entries) => XrefStreamFile(
            [$"<< /Type /Catalog /Pages 2 0 R /Names {(entries == 0 ? 4 : 6)} 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
             Page, comment + "\n<< >>"],
            $"/Size {entries + 6} /W [1 4 0] /Filter /FlateDecode",
            offsets => Compress(entries == 0 ? Rows(offsets) : Rows([.. offsets, offsets[3] + "4 0 obj\n".Length], entries - 1)));
        // Each use of the content stream reads the comment in front of its dictionary again.
        byte[] Repeated(int uses) => Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            Page.Replace("/Resources", $"/Contents [{string.Join(" ", Enumerable.Repeat("4 0 R", uses))}] /Resources"),
            comment + "\n" + TestPdfFile.Stream("q Q")]);

        Accept(File(0));
        Accept(Repeated(1));
        Refuse(File(20_000_000), PdfErrorCode.LimitExceeded, "Too many cross-reference entries", "Open");
        Refuse(File(200_000), PdfErrorCode.MalformedPdf, "does not point to an object header",
            "ListAttachments", "InspectPdfA3Carrier", "WriteWithAttachment");
        Refuse(Repeated(5_000), PdfErrorCode.LimitExceeded, "total syntax byte limit", "ReadPageEvidence", "InspectPdfA3Carrier");
    }

    // Issue 246: a decoded limit in bytes does not bound the objects that the bytes describe.
    private static void ObjectStreamOfEmptyArrays()
    {
        static string Arrays(int count) => "[" + string.Concat(Enumerable.Repeat("[]", count)) + "] >>";
        Accept(ObjectStreamFile(Arrays(10)));
        Refuse(ObjectStreamFile(Arrays(4_000_000)), PdfErrorCode.LimitExceeded, "depth or item limit",
            "ListAttachments", "WriteWithAttachment");
        Refuse(ObjectStreamFile(Arrays(35_000_000)), PdfErrorCode.LimitExceeded, "decoded size limit",
            "ListAttachments", "WriteWithAttachment");
    }

    private static byte[] Build(string[] objects, string trailerEntries = "") =>
        TestPdfFile.Build(objects, trailerEntries, version: "1.7");

    // The attachment is object 5, and further objects start at number 6.
    private static byte[] WithAttachment(string entries, byte[] payload, string? length = null, string[]? further = null) => Build([
        "<< /Type /Catalog /Pages 2 0 R /AF [4 0 R] >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page,
        "<< /Type /Filespec /F (a.xml) /UF (a.xml) /AFRelationship /Data /EF << /F 5 0 R >> >>",
        $"<< /Type /EmbeddedFile {entries} /Length {length ?? $"{payload.Length}"} >>\nstream\n{Encoding.Latin1.GetString(payload)}\nendstream",
        .. further ?? []]);

    // The name dictionary, object 6, is compressed in object stream 4. The value stays open: "<< /Extra " comes before it.
    private static byte[] ObjectStreamFile(string value, int cut = 0)
    {
        byte[] members = Compress(Encoding.Latin1.GetBytes($"6 0 << /Extra {value}"))[..^cut];
        return XrefStreamFile([
            "<< /Type /Catalog /Pages 2 0 R /Names 6 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>", Page,
            $"<< /Type /ObjStm /N 1 /First 4 /Filter /FlateDecode /Length {members.Length} >>\nstream\n" +
                Encoding.Latin1.GetString(members) + "\nendstream"],
            "/Size 7 /W [1 4 0] /Index [0 7]", offsets =>
            {
                byte[] rows = Rows([.. offsets, 4]);
                rows[6 * 5] = 2;
                return rows;
            });
    }

    // Rows of one type byte and four offset bytes. The free object zero comes first. A last offset can fill further rows.
    private static byte[] Rows(long[] offsets, int repeatLast = 0)
    {
        var rows = new byte[5 * (1 + offsets.Length + repeatLast)];
        for (int row = 1; row < rows.Length / 5; row++)
        {
            rows[row * 5] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(rows.AsSpan(row * 5 + 1), (uint)offsets[Math.Min(row, offsets.Length) - 1]);
        }
        return rows;
    }

    // The stream is the object after the given ones. Its offset is the last one passed to the row builder.
    private static byte[] XrefStreamFile(string[] objects, string entries, Func<long[], byte[]> table)
    {
        using var output = new MemoryStream();
        void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
        Write("%PDF-1.7\n%\u00ff\u00ff\u00ff\u00ff\n");
        var offsets = new long[objects.Length + 1];
        for (int i = 0; i < objects.Length; i++)
        {
            offsets[i] = output.Position;
            Write(FormattableString.Invariant($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"));
        }
        offsets[^1] = output.Position;
        byte[] rows = table(offsets);
        Write(FormattableString.Invariant($"{objects.Length + 1} 0 obj\n<< /Type /XRef /Root 1 0 R {entries} /Length {rows.Length} >>\nstream\n"));
        output.Write(rows);
        Write(FormattableString.Invariant($"\nendstream\nendobj\nstartxref\n{offsets[^1]}\n%%EOF\n"));
        return output.ToArray();
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(bytes);
        return output.ToArray();
    }

    private static void Append(PdfDocument pdf, PdfWriteOptions options)
    {
        using var content = new MemoryStream("test"u8.ToArray());
        pdf.WriteWithAttachment(new PdfAttachmentRequest("test.txt", "text/plain", content, 4)
        {
            Relationship = options.Conversion is null ? null : "Data", ModificationTime = DateTimeOffset.UnixEpoch
        }, Stream.Null, options);
    }

    private static bool IsWrite(string operation) => operation.StartsWith("Write", StringComparison.Ordinal) || operation == "RepairPdfA3Carrier";

    private static void Accept(byte[] pdf, [CallerMemberName] string pattern = "")
    {
        foreach (var (open, canWrite) in Openings)
            foreach (var (operation, error) in RunAll(pdf, open, canWrite, pattern))
                if (error is not null)
                    throw new InvalidDataException($"{pattern}: {operation} refused the harmless twin with {error.Code}: {error.Message}");
    }

    // The named operations must report the refusal. The others may succeed when they don't reach the pattern.
    private static void Refuse(byte[] pdf, PdfErrorCode code, string message, params string[] operations) =>
        Refuse(AllocationLimit, pdf, code, message, operations);

    private static void Refuse(long allocationLimit, byte[] pdf, PdfErrorCode code, string message, params string[] operations)
    {
        foreach (var (open, canWrite) in Openings)
        {
            var outcomes = RunAll(pdf, open, canWrite, $"PDF of {pdf.Length} bytes for '{message}'", allocationLimit);
            foreach (string operation in operations.Where(name => canWrite || !IsWrite(name)))
            {
                // A refusal to open the file ends the run before the operation.
                var error = outcomes.GetValueOrDefault(operation) ?? outcomes["Open"];
                if (!outcomes.ContainsKey(operation) || error is null || error.Code != code ||
                    !error.Message.Contains(message, StringComparison.Ordinal))
                    throw new InvalidDataException($"{operation}: expected {code} with '{message}', got " +
                        (error is null ? "no error" : $"{error.Code}: {error.Message}"));
            }
        }
    }

    // Runs every operation within the stack, time and allocation limits. Only a PdfException is a valid failure.
    private static Dictionary<string, PdfException?> RunAll(byte[] pdf, Func<byte[], PdfDocument> open, bool canWrite, string pattern,
        long allocationLimit = AllocationLimit)
    {
        var outcomes = new Dictionary<string, PdfException?>();
        string current = "Open";
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                PdfDocument? document = null;
                Measure("Open", () => document = open(pdf));
                using (document)
                    if (document is not null)
                        foreach (var (name, run) in Operations)
                            if (canWrite || !IsWrite(name)) Measure(name, () => run(document));
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        }, StackBytes) { IsBackground = true };
        thread.Start();
        // A thread that never ends does not keep the process alive after this exception.
        if (!thread.Join(TimeLimit))
            throw new TimeoutException($"{pattern}: all operations together did not finish within {TimeLimit.TotalSeconds} seconds. " +
                $"{Volatile.Read(ref current)} was running.");
        failure?.Throw();
        return outcomes;

        void Measure(string name, Action operation)
        {
            Volatile.Write(ref current, name);
            PdfException? refusal = null;
            long before = GC.GetAllocatedBytesForCurrentThread();
            try { operation(); }
            catch (PdfException error) { refusal = error; }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated > allocationLimit)
                throw new InvalidDataException($"{pattern}: {name} allocated {allocated} bytes.");
            outcomes.Add(name, refusal);
        }
    }
}
