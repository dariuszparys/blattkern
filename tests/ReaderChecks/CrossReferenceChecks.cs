using System.Text;
using Blattkern;

internal static class CrossReferenceChecks
{
    internal static void Run(string fixtures)
    {
        const string zero = "0000000000 65535 f \n";
        string dense = Encoding.Latin1.GetString(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> >>"
        ], version: "1.7"));
        static byte[] Bytes(string pdf) => Encoding.Latin1.GetBytes(pdf);

        CheckUpdate(Bytes(dense));
        CheckUpdate(Bytes(dense.Replace("65535 f", "65536 f")));
        CheckUpdate(Bytes(dense.Replace("0 4\n" + zero, "0 1\n" + zero + "1 3\n")));

        // Same offsets and page tree, renumbered like pdfseparate. Object zero
        // points into the gap, which is not an implicit set of live objects.
        string sparse = dense.Replace("1 0 ", "5 0 ").Replace("2 0 ", "6 0 ").Replace("3 0 ", "7 0 ")
            .Replace("0 4\n" + zero, "0 1\n0000000001 65535 f \n5 3\n").Replace("/Size 4", "/Size 8");
        CheckUpdate(Bytes(sparse));
        Reject(Bytes(sparse.Replace("/Root 5", "/Root 1")), resolve: true);
        Reject(Bytes(sparse.Replace("/Root 5", "/Root 0")));
        Reject(Bytes(sparse.Replace("/Size 8", "/Size 7")));
        Reject(Bytes(sparse.Replace("/Size 8", "/Size 9")));
        Reject(Bytes(sparse.Replace("0000000001 65535", "0000000008 65535")));
        Reject(Bytes(sparse.Replace("0 1\n0000000001 65535 f \n", "")));
        Reject(Bytes(sparse.Replace("5 3\n", "0 1\n0000000001 65535 f \n5 3\n")));
        Reject(Bytes(sparse.Replace("5 3\n", "5 1\n" + zero + "5 3\n")));
        Reject(Bytes(sparse.Replace("5 3\n", "5 250000\n")), code: PdfErrorCode.LimitExceeded);

        string large = sparse.Replace("trailer\n", "2147483647 1\n" + zero + "trailer\n")
            .Replace("/Size 8", "/Size 2147483648");
        using var huge = PdfDocument.Open(Bytes(large));
        CheckPage(huge);
        Reject(Bytes(dense.Replace("65535 f", "65537 f")));
        Reject(Bytes(dense.Replace("65535 f", "65534 f")));
        Reject(Bytes(dense.Replace("00000 n", "65536 n")));
        Reject(Bytes(dense.Replace("00000 n", "65536 f")));
        Reject(Bytes(dense.Replace(zero, "0000000015 65536 n \n")));
        Reject(Bytes(dense.Replace("/Root 1 0 R", "/Root 1 65536 R")));
        Reject(Bytes(sparse.Replace("65535 f", "65536 f")));

        foreach (string file in new[] { "verapdf-a4e-five-files.pdf", "verapdf-a4f-two-files.pdf" })
        {
            var input = File.ReadAllBytes(Path.Combine(fixtures, "corpus", "files", file));
            CheckUpdate(input);
            // ASCII 't' sorts before the UTF-16BE BOM, even when it follows the decoded names.
            CheckUpdate(input, "test.txt");
        }

        string original = File.ReadAllText(Path.Combine(fixtures, "corpus", "files", "verapdf-a4f-two-files.pdf"), Encoding.Latin1);
        Reject(Bytes(original.Replace("/Size 23", "/Size 24")));
        Reject(Bytes(original.Replace("22 0 obj", "21 0 obj")));
        Reject(Bytes(original.Replace("22 0 obj", "22 1 obj")));
        Reject(Bytes(original.Replace("/Index [0 22]", "/Index [1 22]")));
        int offset = original.IndexOf("22 0 obj", StringComparison.Ordinal);
        Reject(Bytes(original.Replace($"startxref\n{offset}", $"startxref\n{offset - 1}")));
        // A pointer into 122 0 obj must not turn it into the missing object 22.
        Reject(Bytes(original.Insert(offset, "1").Replace($"startxref\n{offset}", $"startxref\n{offset + 1}")));
        string revision = Encoding.Latin1.GetString(TestPdfFile.Revise(Bytes(original), 22, "null"));
        string revisedRow = FormattableString.Invariant($"{original.Length:D10} 00000 n");
        string originalRow = FormattableString.Invariant($"{offset:D10} 00000 n");
        using var repeated = PdfDocument.Open(Bytes(revision.Replace(revisedRow, originalRow)));
        CheckPage(repeated);
        Reject(Bytes(revision.Replace(revisedRow, originalRow).Replace($"/Prev {offset}", $"/Prev {offset - 1}")));
        // A later revision cannot substitute a different object for the missing row.
        Reject(Bytes(revision));
        // Nor can it claim the same header for an unrelated object, even via whitespace.
        string alias = Encoding.Latin1.GetString(TestPdfFile.Revise(Bytes(original), 19, "null"));
        Reject(Bytes(alias.Replace(revisedRow, originalRow)));
        Reject(Bytes(alias.Replace(revisedRow, FormattableString.Invariant($"{offset - 1:D10} 00000 n"))));

        CheckMissingZero();
    }

    /// <summary>The first cross-reference stream may omit its own row and the row for object zero, but no other.</summary>
    private static void CheckMissingZero()
    {
        string body = Encoding.Latin1.GetString(TestPdfFile.Build([
            "null",
            "<< /Type /Catalog /Pages 3 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [4 0 R] >>",
            "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 200 200] /Resources << >> >>"
        ], version: "1.7"));
        body = body[..body.IndexOf("xref\n", StringComparison.Ordinal)];

        // Rows cover the objects from first to last. The stream itself is object 5.
        byte[] File(int first, int last, string? index = null, int size = 6, string header = "5 0 obj", int shift = 0)
        {
            var rows = new StringBuilder();
            for (int number = first; number <= last; number++)
            {
                int row = number == 0 ? 0 : body.IndexOf($"{number} 0 obj", StringComparison.Ordinal);
                rows.Append(number == 0 ? '\0' : '\u0001').Append((char)(row >> 8)).Append((char)(row & 255));
            }
            index ??= $"{first} {last - first + 1}";
            return Encoding.Latin1.GetBytes($"{body}{header}\n<< /Type /XRef /Size {size} /Root 2 0 R /W [1 2 0] " +
                $"/Index [{index}] /Length {rows.Length} >>\nstream\n{rows}\nendstream\nendobj\n" +
                $"startxref\n{body.Length + shift}\n%%EOF\n");
        }

        CheckUpdate(File(0, 4));
        CheckUpdate(File(1, 4));
        Reject(File(2, 4)); // Object 1 is missing too.
        Reject(File(1, 3)); // Object 4 is missing too.
        Reject(File(1, 4, "1 2 3 2"));
        Reject(File(1, 4, size: 7));
        Reject(File(1, 4, header: "4 0 obj"));
        Reject(File(1, 4, header: "5 1 obj"));
        Reject(File(1, 4, shift: -1));

        // A later revision cannot give the missing number to a different object.
        byte[] Revise(int number) => Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(
            TestPdfFile.Revise(File(1, 4), number, "null")).Replace("/Root 1 0 R", "/Root 2 0 R"));
        CheckUpdate(Revise(1));
        Reject(Revise(5));
    }

    private static void CheckUpdate(byte[] input, string key = "0-test.txt")
    {
        using var pdf = PdfDocument.Open(input);
        CheckPage(pdf);
        var original = pdf.ListAttachments().Select(a => (a.DisplayName, Bytes: pdf.ReadAttachment(a.Handle))).ToArray();
        using var output = new MemoryStream();
        using var content = new MemoryStream("test"u8.ToArray());
        pdf.WriteWithAttachment(new PdfAttachmentRequest(key, "text/plain", content, 4), output);
        byte[] result = output.ToArray();
        using var reopened = PdfDocument.Open(result);
        CheckPage(reopened);
        var files = reopened.ListAttachments();
        if (!result.AsSpan().StartsWith(input) || files.Count != original.Length + 1 ||
            files[0].DisplayName != key || !reopened.ReadAttachment(files[0].Handle).Span.SequenceEqual("test"u8))
            throw new InvalidDataException("Invalid attachment revision.");
        for (int i = 0; i < original.Length; i++)
            if (files[i + 1].DisplayName != original[i].DisplayName ||
                !reopened.ReadAttachment(files[i + 1].Handle).Span.SequenceEqual(original[i].Bytes.Span))
                throw new InvalidDataException("Lost an existing embedded file.");
    }

    private static void CheckPage(PdfDocument pdf)
    {
        if (pdf.ReadPageEvidence() is not [{ Error: null, Glyphs.Count: 0, ImageCount: 0 }])
            throw new InvalidDataException("Expected a single blank page.");
    }

    private static void Reject(byte[] input, bool resolve = false, PdfErrorCode code = PdfErrorCode.MalformedPdf)
    {
        try
        {
            using var pdf = PdfDocument.Open(input);
            if (resolve) pdf.ListAttachments();
        }
        catch (PdfException error) when (error.Code == code) { return; }
        throw new InvalidDataException($"Expected {code} for invalid cross-reference data.");
    }
}
