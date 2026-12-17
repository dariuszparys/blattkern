using System.Buffers.Binary;
using System.Text;
using Blattkern;

internal static class OffsetChecks
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Count 1 /Kids [3 0 R] >>";
    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources << >> >>";
    private const string Info = "<< /Producer (offset check) >>";
    private const string Trailer = "/Info 4 0 R /ID [<abcd><abcd>]";

    internal static void Run()
    {
        // Microsoft Print to PDF points to the LF immediately before each object.
        CheckRoundTrip(Classic("\n"));
        // Spire.PDF counts the CRLF after the object stream header in every relative offset.
        CheckRoundTrip(Compressed(gap: "\r\n"));
        CheckRoundTrip(Compressed(beforeContainer: "\n"));
        CheckRoundTrip(Compressed(beforeXref: "\n"));
        const string whitespace = "\0\t\n\f\r ";
        CheckRoundTrip(Compressed(gap: whitespace, beforeContainer: whitespace, beforeXref: whitespace), archival: false);
        CheckRoundTrip(Compressed(gap: whitespace, beforeContainer: whitespace + "\r", beforeXref: whitespace + "\r\n"));
        foreach (string indent in new[] { " ", "\t", "\0", "\f", "\n\t " })
        {
            // Only physical object numbers need a preceding EOL. Compressed slots have no object header.
            CheckRoundTrip(Classic(indent), archival: false);
            CheckRoundTrip(Compressed(beforeContainer: indent), archival: false);
            CheckRoundTrip(Compressed(beforeXref: indent), archival: false);
            CheckRoundTrip(Compressed(gap: indent));
        }

        // The xref can also point exactly at a number which is not at the start of its line.
        byte[] exact = Classic("\n");
        int start = exact.AsSpan().IndexOf("3 0 obj"u8);
        exact[start - 1] = (byte)' ';
        int row = exact.AsSpan().IndexOf("0000000000 65535 f "u8) + 3 * 20;
        Encoding.ASCII.GetBytes(FormattableString.Invariant($"{start:D10}"), exact.AsSpan(row, 10));
        CheckRoundTrip(exact, archival: false);

        // Only the effective definition matters. The attachment revision always replaces the catalog.
        CheckRoundTrip(TestPdfFile.Revise(exact, 3, Page, Trailer));
        CheckRoundTrip(TestPdfFile.Revise(exact, 4, Info, Trailer), archival: false);
        byte[] catalog = Classic("\n");
        catalog[catalog.AsSpan().IndexOf("1 0 obj"u8) - 1] = (byte)' ';
        CheckRoundTrip(catalog);
        CheckObjectDelimiters();
        CheckStreamDelimiters();
        CheckFileRevisions();

        foreach (string invalid in new[] { " x ", " %comment\n" })
        {
            Reject(Classic(invalid));
            Reject(Compressed(gap: invalid));
            Reject(Compressed(beforeContainer: invalid));
            Reject(Compressed(beforeXref: invalid), atOpen: true);
        }

        // A row may point before the header. The section pointer must identify it exactly.
        Reject(Compressed(beforeXref: "\n", startAdjustment: -1), atOpen: true);
        Reject(Compressed(beforeXref: "\n", selfGeneration: 1), atOpen: true);
        Reject(Replace(Compressed(beforeXref: "\n"), "6 0 obj\n<< /Type /XRef", "5 0 obj\n<< /Type /XRef"), atOpen: true);
        Reject(Compressed(gap: "\r\n", firstOffset: -1));
        Reject(Compressed(gap: "\r\n", firstOffset: 9999));
        byte[] wrongObject = Classic("\n");
        wrongObject[wrongObject.AsSpan().IndexOf("1 0 obj"u8)] = (byte)'9';
        Reject(wrongObject);

        // The same /ObjStm name and length are available uncompressed and in a separate object stream.
        CheckRoundTrip(Compressed(streamType: "7 0 R", streamLength: "12 0 R"));
        Reject(Compressed(streamType: "10 0 R"));
        Reject(Compressed(streamType: "7 0 R", streamLength: "11 0 R"));
        Reject(Compressed(streamType: "8 0 R"));
        Reject(Compressed(streamType: "1 0 R"));
        Reject(Compressed(streamType: "13 0 R"));
        Reject(Compressed(xrefType: "8 0 R"), atOpen: true);
    }

    private static byte[] Classic(string prefix) =>
        TestPdfFile.Build([Catalog, Pages, Page, Info], Trailer, "1.7", objectPrefix: prefix);

    private static void CheckObjectDelimiters()
    {
        // Keep every xref offset fixed. One white-space character separates each pair of tokens.
        foreach (string header in new[] { "\n3\t0\tobj\r", "\n3\n0\nobj\n", "\n3\f0\0obj\n" })
            CheckRoundTrip(Replace(Classic("\n"), "\n3 0 obj\n", header));
        foreach (string header in new[] { "3  0 obj\n", "3 0  obj\n", "3\r\n0 obj\n", "\n3 0 obj ", "\n3 0 obj\t" })
            CheckRoundTrip(Replace(Classic("\n"), "\n3 0 obj\n", header), archival: false);
        CheckRoundTrip(Replace(Classic("\n"), ">>\nendobj\n\n4", ">> endobj\n\n4"), archival: false);
        CheckRoundTrip(Replace(Classic("\n"), ">>\nendobj\n\n4", ">>\nendobj \n4"), archival: false);

        // The real endobj follows the declared stream length, even with keyword-like bytes in the payload.
        const string stream = "<< /Length 6 0 R >>\nstream\nx endstream endobj y\nendstream";
        var bytes = TestPdfFile.Build([Catalog, Pages, Page, Info, stream, "20"], Trailer, "1.7");
        CheckRoundTrip(bytes);
        CheckRoundTrip(Replace(bytes, "endstream\nendobj", "endstream endobj"), archival: false);
        CheckRoundTrip(Replace(bytes, "endstream\nendobj\n", "endstream\nendobj "), archival: false);
        CheckRoundTrip(Replace(bytes, "20\nendobj", "20 endobj"), archival: false);
    }

    private static void CheckStreamDelimiters()
    {
        // A payload may itself end with CR or LF. Only bytes *after* /Length can delimit it.
        foreach (bool indirect in new[] { false, true })
        foreach (string data in new[] { "", "q Q", "q Q\r", "q Q\n", "q Q\r\n", "\0ÿ endstream endobj\n" })
        foreach (string ending in new[] { "\n", "\r", "\r\n", "" })
        {
            string size = FormattableString.Invariant($"{data.Length}");
            string length = indirect ? "6 0 R" : size;
            string stream = $"<< /Length {length} >>\nstream\n{data}{ending}endstream";
            byte[] bytes = TestPdfFile.Build([Catalog, Pages, Page, Info, stream, size], Trailer, "1.7");
            CheckRoundTrip(bytes, archival: ending.Length > 0, clause: "6.1.7.1");
            if (ending.Length == 0)
                CheckRoundTrip(TestPdfFile.Revise(bytes, 5, TestPdfFile.Stream(data), Trailer));
        }

        // Conversion re-emits an embedded stream with a missing Subtype, preserving every
        // declared byte and appending a fresh delimiter. Registration retains the original.
        const string root = "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(old) 5 0 R] >> >> >>";
        const string spec = "<< /Type /Filespec /F (old) /EF << /F 6 0 R >> >>";
        const string file = "<< /Type /EmbeddedFile /Length 6 >>\nstream\nHello\nendstream";
        using var pdf = PdfDocument.Open(TestPdfFile.Build([root, Pages, Page, Info, spec, file], Trailer, "1.7"));
        CheckInspection(pdf, archival: true);
        HeaderChecks.CheckArchivalUpdates(pdf, allowed: false, conversionAllowed: true);
    }

    private static void CheckFileRevisions()
    {
        // Only conversion fills in missing AFRelationship and Subtype. Registration must refuse
        // the same carrier because it leaves the existing file specification and stream intact.
        foreach (int number in new[] { 5, 6 })
        foreach (bool rewrite in new[] { true, false })
        {
            const string root = "<< /Type /Catalog /Pages 2 0 R /AF [5 0 R] /Names << /EmbeddedFiles << /Names [(old) 5 0 R] >> >> >>";
            string relationship = number == 5 && rewrite ? "" : "/AFRelationship /Unspecified";
            string subtype = number == 6 && rewrite ? "" : "/Subtype /text#2Fplain";
            string spec = $"<< /Type /Filespec /F (old) /UF (old) /EF << /F 6 0 R /UF 6 0 R >> {relationship} >>";
            string file = $"<< /Type /EmbeddedFile /Length 5 {subtype} >>\nstream\nHello\nendstream";
            // A second pass over 1,500 values would exceed this operation's limit. Exercise
            // both unrelated objects and private metadata on a standalone file specification.
            string array = "[" + string.Concat(Enumerable.Repeat("0 ", 49)) + "]";
            string arrays = string.Concat(Enumerable.Repeat(array, 30));
            Check([root, Pages, Page, Info, spec, file, .. Enumerable.Repeat(array, 30)]);
            Check([Catalog, Pages, Page, Info, spec[..^2] + $"/Private [{arrays}] >>", file]);

            void Check(string[] objects)
            {
                byte[] bytes = TestPdfFile.Build(objects, Trailer, "1.7", objectPrefix: "\n");
                string token = FormattableString.Invariant($"{number} 0 obj");
                using var pdf = PdfDocument.Open(Replace(bytes, "\n" + token, " " + token),
                    options: new PdfOpenOptions { MaximumParsedValues = 2500 });
                CheckInspection(pdf, rewrite);
                HeaderChecks.CheckArchivalUpdates(pdf, allowed: false, conversionAllowed: rewrite);
            }
        }
    }

    private static byte[] Replace(byte[] input, string original, string replacement)
    {
        int start = input.AsSpan().IndexOf(Encoding.Latin1.GetBytes(original));
        if (start < 0 || original.Length != replacement.Length)
            throw new InvalidDataException("Invalid fixed-width object edit.");
        byte[] result = input.ToArray();
        Encoding.Latin1.GetBytes(replacement, result.AsSpan(start));
        return result;
    }

    private static byte[] Compressed(string gap = "", string beforeContainer = "", string beforeXref = "",
        int startAdjustment = 0, ushort selfGeneration = 0, int? firstOffset = null,
        string streamType = "/ObjStm", string? streamLength = null, string xrefType = "/XRef")
    {
        var pairs = new StringBuilder();
        var body = new StringBuilder(gap);
        string[] members = [Catalog, Pages, Page, Info];
        for (int i = 0; i < members.Length; i++)
        {
            int relative = i == 0 ? firstOffset ?? body.Length : body.Length;
            pairs.Append(FormattableString.Invariant($"{i + 1} {relative} "));
            body.Append(members[i]).Append('\n');
        }

        using var output = new MemoryStream();
        void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
        Write("%PDF-1.7\n%âãÏÓ\n");
        long container = output.Position;
        Write(beforeContainer);
        string length = FormattableString.Invariant($"{pairs.Length + body.Length}");
        Write(FormattableString.Invariant($"5 0 obj\n<< /Type {streamType} /N 4 /First {pairs.Length} /Length {streamLength ?? length} >>\n"));
        Write($"stream\n{pairs}{body}\nendstream\nendobj\n");
        long type = output.Position;
        Write("7 0 obj\n/ObjStm\nendobj\n");
        long xrefName = output.Position;
        Write("8 0 obj\n/XRef\nendobj\n");
        long parameters = output.Position;
        string data = $"10 0 11 8 /ObjStm {length}";
        Write(FormattableString.Invariant($"9 0 obj\n<< /Type /ObjStm /N 2 /First 10 /Length {data.Length} >>\nstream\n{data}\nendstream\nendobj\n"));
        long lengthObject = output.Position;
        Write($"12 0 obj\n{length}\nendobj\n");
        long self = output.Position;
        Write(beforeXref);
        long xref = output.Position;
        Write($"6 0 obj\n<< /Type {xrefType} /Size 13 /Root 1 0 R /Info 4 0 R /ID [<abcd><abcd>] /W [1 4 2] /Length 91 >>\nstream\n");
        Row(0, 0, 65535);
        for (ushort i = 0; i < members.Length; i++) Row(2, 5, i);
        Row(1, container, 0);
        Row(1, self, selfGeneration);
        Row(1, type, 0);
        Row(1, xrefName, 0);
        Row(1, parameters, 0);
        Row(2, 9, 0);
        Row(2, 9, 1);
        Row(1, lengthObject, 0);
        Write(FormattableString.Invariant($"\nendstream\nendobj\nstartxref\n{xref + startAdjustment}\n%%EOF\n"));
        return output.ToArray();

        void Row(byte kind, long field, ushort slot)
        {
            Span<byte> row = stackalloc byte[7];
            row[0] = kind;
            BinaryPrimitives.WriteUInt32BigEndian(row[1..], checked((uint)field));
            BinaryPrimitives.WriteUInt16BigEndian(row[5..], slot);
            output.Write(row);
        }
    }

    private static void CheckInspection(PdfDocument pdf, bool archival, string clause = "6.1.9")
    {
        try
        {
            if (pdf.InspectPdfA3Carrier() is not { HasPdfA3Header: true, Findings.Count: 0 } || !archival)
                throw new InvalidDataException($"Incorrect PDF/A-3 delimiter classification for {clause}.");
        }
        catch (PdfException error) when (!archival && error.Code == PdfErrorCode.UnsupportedFeature &&
            error.Message.Contains(clause, StringComparison.Ordinal)) { }
    }

    private static void CheckRoundTrip(byte[] input, bool archival = true, string clause = "6.1.9")
    {
        using var pdf = PdfDocument.Open(new MemoryStream(input));
        if (pdf.ListAttachments().Count != 0 || pdf.ReadInformation().Producer != "offset check" ||
            pdf.ReadPageEvidence() is not [{ Error: null }])
            throw new InvalidDataException("Unexpected reader result for an indexed object.");
        CheckInspection(pdf, archival, clause);
        HeaderChecks.CheckArchivalUpdates(pdf, archival);
        using var output = new MemoryStream();
        using var content = new MemoryStream("test"u8.ToArray());
        pdf.WriteWithAttachment(new PdfAttachmentRequest("test.txt", "text/plain", content, 4), output);
        byte[] result = output.ToArray();
        using var reopened = PdfDocument.Open(result);
        var file = reopened.ListAttachments().Single();
        if (!result.AsSpan().StartsWith(input) || !reopened.ReadAttachment(file.Handle).Span.SequenceEqual("test"u8) ||
            reopened.ReadInformation().Producer != "offset check" || reopened.ReadPageEvidence() is not [{ Error: null }])
            throw new InvalidDataException("The update did not preserve the carrier and attachment.");
    }

    private static void Reject(byte[] input, bool atOpen = false)
    {
        try
        {
            using var pdf = PdfDocument.Open(input);
            if (!atOpen) pdf.ListAttachments();
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf) { return; }
        throw new InvalidDataException("Accepted an invalid indexed object or section.");
    }
}
