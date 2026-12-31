using System.Globalization;
using Blattkern;

/// <summary>The description and dates that tell files with the same name apart.</summary>
internal static class AttachmentDetailChecks
{
    internal static void Run()
    {
        CheckSameNames();
        CheckDescriptions();
        CheckDates();
        CheckDamage();
    }

    private static void CheckSameNames()
    {
        using var pdf = PdfDocument.Open(TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /AF [4 0 R 5 0 R] >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /AF [5 0 R 4 0 R] >>",
            "<< /Type /Filespec /F (flow.csv) /Desc (Pump A) /AFRelationship /Data /EF << /F 6 0 R >> >>",
            "<< /Type /Filespec /F (flow.csv) /Desc 8 0 R /AFRelationship /Source /EF << /F 7 0 R >> >>",
            File("a", "/Params << /CreationDate (D:20260513080000Z) /ModDate (D:20260514093000+02'00') >>"),
            File("b", "/Params 9 0 R"),
            "(Pump B)",
            "<< /CreationDate 10 0 R >>",
            "(D:20260601)"
        ], version: "1.7"));
        var files = pdf.ListAttachments();
        Check(files is [
        { DisplayName: "flow.csv", Description: "Pump A", Relationship: "Data" },
        { DisplayName: "flow.csv", Description: "Pump B", Relationship: "Source", ModificationTime: null }],
            "Expected each file's own description and an unknown date.");
        Same(files[0].CreationTime, new DateTimeOffset(2026, 5, 13, 8, 0, 0, TimeSpan.Zero));
        Same(files[0].ModificationTime, new DateTimeOffset(2026, 5, 14, 9, 30, 0, TimeSpan.FromHours(2)));
        Same(files[1].CreationTime, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        Check(pdf.ReadAttachment(files.Single(file => file.Description == "Pump B").Handle).Span.SequenceEqual("b"u8),
            "Expected the content of the chosen file.");

        var onPage = pdf.ListPageAttachments()[0].Attachments;
        for (int i = 0; i < 2; i++)
        {
            var (file, linked) = (files[i], onPage[1 - i]);
            Check(linked.Handle == file.Handle && linked.Description == file.Description, "Both listings must agree.");
            Same(linked.CreationTime, file.CreationTime);
            Same(linked.ModificationTime, file.ModificationTime);
        }
        Check(pdf.ListFileSpecifications() is [
        { Description: "Pump A", CreationTime: null, ModificationTime: null }, { Description: "Pump B" }],
            "A listing without stream headers still has descriptions.");
    }

    private static void CheckDescriptions()
    {
        foreach (var (entry, expected) in new (string, string?)[]
                 {
                     ("", null), ("/Desc null", null), ("/Desc ()", ""),
                     ("/Desc <FEFF0050007200FC00660075006E0067>", "Prüfung"),
                     ("/Desc <EFBBBF5072C3BC66756E67>", "Prüfung"),
                     ("/Desc <5072FC66756E67A0>", "Prüfung€"),
                     ("/Desc <FEFF0041D800>", "A\uFFFD"),
                 })
            Check(Single(entry, "").Description == expected, $"Unexpected description for {entry}.");
    }

    private static void CheckDates()
    {
        foreach (string missing in new[] { "", "/Params null", "/Params << >>", "/Params << /ModDate null /CreationDate null >>" })
            Check(Single("", missing) is { CreationTime: null, ModificationTime: null }, $"Expected no dates for {missing}.");
        Same(Single("", "/Params << /ModDate (D:20260514093000-05'30') >>").ModificationTime,
            new DateTimeOffset(2026, 5, 14, 9, 30, 0, new TimeSpan(-5, -30, 0)));
        Same(Single("", "/Params << /ModDate (D:20260514093000) >>").ModificationTime,
            new DateTimeOffset(2026, 5, 14, 9, 30, 0, TimeSpan.Zero));
    }

    /// <summary>These files opened before their descriptions and dates were read, so damage there must not hide them.</summary>
    private static void CheckDamage()
    {
        // Object 1 is a dictionary, 5 a stream, 6 a reference to itself and 99 does not exist.
        foreach (string damaged in new[] { "42", "/Name", "[(text)]", "1 0 R", "5 0 R", "6 0 R", "99 0 R" })
        {
            var file = Single($"/Desc {damaged}", $"/Params << /Size 4 /CreationDate {damaged} /ModDate {damaged} >>");
            Check(file is { DisplayName: "data.csv", DeclaredSize: 4, Description: null, CreationTime: null, ModificationTime: null },
                $"Expected a file without details for {damaged}.");
        }
        // Each object exceeds a limit for a single object: string size, nested parentheses and nested arrays.
        foreach (string oversized in new[] { $"({new string('x', (1 << 20) + 1)})", new string('(', 70) + new string(')', 70),
                     new string('[', 70) + new string(']', 70) })
            Check(Single("/Desc 7 0 R", "/Params << /ModDate 7 0 R /CreationDate 7 0 R >>", oversized) is
                { Description: null, CreationTime: null, ModificationTime: null }, "Expected a file without oversized details.");
        // The descriptions add up to more than one operation may parse. That must not look like missing descriptions.
        using (var pdf = PdfDocument.Open(Carrier("/Desc 7 0 R", "", $"({new string('x', 1 << 20)})", copies: 80)))
        {
            PdfErrorCode? code = null;
            try { pdf.ListAttachments(); }
            catch (PdfException error) { code = error.Code; }
            Check(code == PdfErrorCode.LimitExceeded, "Expected the operation limit.");
        }
        foreach (string invalid in new[] { "yesterday", "D:20261314", "D:20260230", "D:20260514093000+99'00'",
                     "D:20260514240000Z", "D:2026051424", "" })
            Check(Single("", $"/Params << /ModDate ({invalid}) /CreationDate (D:2026) >>") is
                { ModificationTime: null, CreationTime.Year: 2026 }, $"Expected no date for '{invalid}'.");
    }

    private static PdfAttachment Single(string specification, string header, string detail = "null")
    {
        using var pdf = PdfDocument.Open(Carrier(specification, header, detail));
        var file = pdf.ListAttachments().Single();
        Check(pdf.ReadAttachment(file.Handle).Span.SequenceEqual("data"u8), "The file must stay available.");
        return file;
    }

    // Each copy is a direct specification, so it is a separate attachment.
    private static byte[] Carrier(string specification, string header, string detail, int copies = 1) => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R /AF 4 0 R >>",
        "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R >>",
        $"[{string.Join(' ', Enumerable.Repeat($"<< /Type /Filespec /F (data.csv) {specification} /EF << /F 5 0 R >> >>", copies))}]",
        File("data", header),
        "6 0 R",
        detail
    ], version: "1.7");

    private static string File(string content, string header) => string.Create(CultureInfo.InvariantCulture,
        $"<< /Type /EmbeddedFile /Length {content.Length} {header} >>\nstream\n{content}\nendstream");

    // DateTimeOffset equality ignores the offset.
    private static void Same(DateTimeOffset? actual, DateTimeOffset? expected) =>
        Check(actual is { } a && expected is { } e ? a.EqualsExact(e) : actual == expected, $"Expected {expected:O}, found {actual:O}.");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
