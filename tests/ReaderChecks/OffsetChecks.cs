using System.Buffers.Binary;
using System.Text;
using Blattkern;

internal static class OffsetChecks
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Count 1 /Kids [3 0 R] >>";
    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources << >> >>";
    private const string Info = "<< /Producer (offset check) >>";

    internal static void Run()
    {
        // Microsoft Print to PDF points to the LF immediately before each object.
        CheckRoundTrip(Classic("\n"));
        // Spire.PDF counts the CRLF after the object stream header in every relative offset.
        CheckRoundTrip(Compressed(gap: "\r\n"));
        CheckRoundTrip(Compressed(beforeContainer: "\n"));
        CheckRoundTrip(Compressed(beforeXref: "\n"));
        const string whitespace = "\0\t\n\f\r ";
        CheckRoundTrip(Compressed(gap: whitespace, beforeContainer: whitespace, beforeXref: whitespace));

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
        TestPdfFile.Build([Catalog, Pages, Page, Info], "/Info 4 0 R", "1.7", objectPrefix: prefix);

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
        Write($"6 0 obj\n<< /Type {xrefType} /Size 13 /Root 1 0 R /Info 4 0 R /W [1 4 2] /Length 91 >>\nstream\n");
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

    private static void CheckRoundTrip(byte[] input)
    {
        using var pdf = PdfDocument.Open(new MemoryStream(input));
        if (pdf.ListAttachments().Count != 0 || pdf.ReadInformation().Producer != "offset check" ||
            pdf.ReadPageEvidence() is not [{ Error: null }] || pdf.InspectPdfA3Carrier().Findings.Count != 0)
            throw new InvalidDataException("Unexpected reader result for an indexed object.");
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
