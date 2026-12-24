using System.Globalization;
using System.Text;
using Blattkern;

internal static class PumpReport
{
    private const int PageWidth = 420, PageHeight = 400;
    private const int ResultSize = 22, ResultRight = 384, ResultBaseline = 298;
    private static readonly DateTimeOffset Measured = new(2026, 9, 8, 14, 0, 0, TimeSpan.FromHours(2));

    internal static void Create(string fixtures, string output)
    {
        byte[] flow = Input("flow.csv"), pressure = Input("pressure.csv"), procedure = Input("procedure.txt");
        using var pdf = PdfDocument.Open(Draw(File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf")), flow, pressure));
        string path = Path.Combine(output, "pump.pdf");
        Directory.CreateDirectory(output);

        // Each CSV file belongs to one page. The procedure names no page, so it belongs to the whole report.
        pdf.WriteWithAttachments(
        [
            Request("flow.csv", "text/csv", "Data", flow) with { PageNumbers = [1] },
            Request("pressure.csv", "text/csv", "Data", pressure) with { PageNumbers = [2] },
            Request("procedure.txt", "text/plain", "Supplement", procedure)
        ], path, new PdfWriteOptions
        {
            Conversion = new PdfA3ConversionOptions(Input("sRGB-v2-magic.icc"))
            {
                Metadata = new PdfA3Metadata { Title = "Pump test PT-07", Author = "Müller & Lee", CreationTime = Measured }
            }
        });

        using var report = PdfDocument.Open(path);
        var pages = report.ListPageAttachments();
        if (pages.Count != 2) throw new InvalidDataException("Expected two pages.");
        CheckFile(report, pages[0].Attachments.Single(), "flow.csv", flow);
        CheckFile(report, pages[1].Attachments.Single(), "pressure.csv", pressure);
        var linked = pages.SelectMany(page => page.Attachments).Select(file => file.Handle).ToHashSet();
        CheckFile(report, report.ListAttachments().Single(file => !linked.Contains(file.Handle)), "procedure.txt", procedure);
        foreach (var page in pages) _ = Read(path, page.Number);

        byte[] Input(string name) => File.ReadAllBytes(Path.Combine(fixtures, "report", name));
    }

    /// <summary>Recovers the readings behind one page and checks its printed result, using only the PDF.</summary>
    internal static string Read(string path, int number)
    {
        using var report = PdfDocument.Open(path);
        var page = report.ListPageAttachments().SingleOrDefault(page => page.Number == number)
            ?? throw new InvalidDataException($"The report has no page {number}.");
        if (page.Attachments is not [{ Relationship: "Data" } data])
            throw new InvalidDataException($"Page {number} needs one linked data file.");
        string csv = Encoding.ASCII.GetString(report.ReadAttachment(data.Handle).Span);

        var evidence = report.ReadPageEvidence().Single(page => page.Number == number);
        if (evidence.Error is { } error) throw new InvalidDataException($"Could not read page {number}: {error}");
        string printed = ReadResult(evidence);
        string calculated;
        try { calculated = Result(csv); }
        catch (Exception parseError) when (parseError is FormatException or ArithmeticException)
        {
            throw new InvalidDataException($"Page {number} has invalid readings in {data.DisplayName}.", parseError);
        }
        if (printed != calculated)
            throw new InvalidDataException($"Page {number} prints {printed}, but {data.DisplayName} gives {calculated}.");
        return $"Page {number}: {data.DisplayName}\n{csv}Printed {printed}, recalculated {calculated}";
    }

    private static string ReadResult(PdfPageEvidence page)
    {
        // Only the result uses 22 pt. Also check other sizes in its area for overlapping text.
        var line = page.Glyphs.Where(g => g.PointSize == ResultSize ||
            (g.Start.X >= PageWidth / 2 && Math.Abs(g.Start.Y - ResultBaseline) < ResultSize)).ToArray();
        if (page.Rotation != 0 || page.CropBox != new PdfPageBounds(0, 0, PageWidth, PageHeight) || line.Length == 0)
            throw BadResult();

        // Follow the advances back from the right margin, allowing for rounding in the PDF coordinates.
        double edge = ResultRight;
        for (int i = line.Length - 1; i >= 0; i--)
        {
            var glyph = line[i];
            if (glyph.PointSize != ResultSize || glyph.RenderingMode != PdfTextRenderingMode.Fill ||
                glyph.Orientation != PdfGlyphOrientation.Horizontal || glyph.Start.Y != ResultBaseline ||
                glyph.Start.X < PageWidth / 2 || glyph.Start.X >= glyph.End.X || Math.Abs(glyph.End.X - edge) > 0.000001 ||
                !glyph.HasUnicodeMapping || glyph.Unicode.Length != 1)
                throw BadResult();
            edge = glyph.Start.X;
        }
        return string.Concat(line.Select(g => g.Unicode));

        InvalidDataException BadResult() => new($"Page {page.Number} needs one visible result in the expected position.");
    }

    // The files have a header and rows of unquoted numbers. The header says which result they support.
    private static string Result(string csv)
    {
        var rows = Rows(csv);
        if (rows.Length < 2 || rows.Skip(1).Any(row => row.Length != rows[0].Length))
            throw new InvalidDataException("Expected a header followed by complete rows of readings.");
        return string.Join(',', rows[0]) switch
        {
            "run,volume_ml,seconds" => FormattableString.Invariant($"{Sum(1) * 60 / (Sum(2) * 1000):F3} L/min"),
            "run,pressure_bar" => FormattableString.Invariant($"{Sum(1) / (rows.Length - 1):F3} bar"),
            var header => throw new InvalidDataException($"Unknown readings: {header}")
        };

        decimal Sum(int column) => rows.Skip(1).Sum(row => decimal.Parse(row[column], CultureInfo.InvariantCulture));
    }

    private static string[][] Rows(string csv) =>
        [.. csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(','))];

    private static PdfAttachmentRequest Request(string name, string mediaType, string relationship, byte[] content) =>
        new(name, mediaType, new MemoryStream(content), content.Length) { Relationship = relationship, ModificationTime = Measured };

    private static void CheckFile(PdfDocument report, PdfAttachment file, string name, byte[] expected)
    {
        if (file.DisplayName != name || !report.ReadAttachment(file.Handle).Span.SequenceEqual(expected))
            throw new InvalidDataException($"Expected the original {name}, found {file.DisplayName}.");
    }

    private static byte[] Draw(byte[] fontBytes, byte[] flow, byte[] pressure)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.RegisterFont(fontBytes);
        Page(1, "Mean flow rate", "flow.csv", flow, "Run", "Volume (mL)", "Time (s)");
        Page(2, "Mean outlet pressure", "pressure.csv", pressure, "Run", "Pressure (bar)");
        return builder.Finish();

        void Page(int number, string title, string file, byte[] content, params string[] headings)
        {
            string csv = Encoding.ASCII.GetString(content);
            var page = builder.AddPage(PageWidth, PageHeight);
            page.DrawText(font, 10, "PUMP TEST PT-07", 36, 356);
            Right("8 September 2026", 384, 356, 10);
            page.DrawLine(36, 344, 384, 344, 1);
            page.DrawText(font, 14, title, 36, 300);
            Right(Result(csv), ResultRight, ResultBaseline, ResultSize);
            Row(headings, 246);
            page.DrawLine(36, 236, 384, 236, 0.6);
            int y = 214;
            foreach (var row in Rows(csv).Skip(1))
            {
                Row(row, y);
                y -= 23;
            }
            page.DrawText(font, 11, $"Readings in {file}   /   Procedure in procedure.txt", 36, 104);
            page.DrawLine(36, 66, 384, 66, 1);
            Right(FormattableString.Invariant($"{number} / 2"), 384, 45, 10);

            void Row(string[] cells, int baseline)
            {
                page.DrawText(font, 11, cells[0], 36, baseline);
                for (int i = 1; i < cells.Length; i++) Right(cells[i], i == cells.Length - 1 ? 384 : 242, baseline, 11);
            }

            void Right(string text, int edge, int baseline, double size) =>
                page.DrawText(font, size, text, edge - builder.MeasureText(font, size, text).Advance, baseline);
        }
    }
}
