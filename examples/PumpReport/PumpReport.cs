using System.Globalization;
using System.Text;
using Blattkern;

internal static class PumpReport
{
    private const int PageWidth = 420, PageHeight = 400;
    private const int ResultSize = 22, ResultRight = 384, ResultBaseline = 298;
    private const int ReadingSize = 9, HeadingHeight = 20, BarStart = 76, BarEnd = 336;
    // Each chart on page 4 shows one column of a file. The same readings are printed on another page.
    private static readonly Chart[] Charts =
    [
        new("Volume", "mL", "flow.csv", 1, new PdfFigure(4, new PdfPageBounds(30, 236, 390, 312), "Volume")),
        new("Outlet pressure", "bar", "pressure.csv", 2, new PdfFigure(4, new PdfPageBounds(30, 154, 390, 230), "Outlet pressure")),
        new("Water temperature", "°C", "temperature.csv", 3, new PdfFigure(4, new PdfPageBounds(30, 72, 390, 148), "Water temperature"))
    ];
    private static readonly DateTimeOffset Measured = new(2026, 9, 8, 14, 0, 0, TimeSpan.FromHours(2));

    private sealed record Chart(string Title, string Unit, string File, int DataPage, PdfFigure Figure);

    internal static void Create(string fixtures, string output)
    {
        byte[] flow = Input("flow.csv"), pressure = Input("pressure.csv"),
            temperature = Input("temperature.csv"), procedure = Input("procedure.txt");
        using var pdf = PdfDocument.Open(Draw(File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf")), flow, pressure, temperature));
        string path = Path.Combine(output, "pump.pdf");
        Directory.CreateDirectory(output);

        // Each CSV file belongs to one results page and one chart. The procedure names no page, so it belongs to the whole report.
        pdf.WriteWithAttachments(
        [
            Request("flow.csv", "text/csv", "Data", flow) with { PageNumbers = [1], Figures = [Charts[0].Figure] },
            Request("pressure.csv", "text/csv", "Data", pressure) with { PageNumbers = [2], Figures = [Charts[1].Figure] },
            Request("temperature.csv", "text/csv", "Data", temperature) with { PageNumbers = [3], Figures = [Charts[2].Figure] },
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
        if (pages.Count != 4 || pages[3].Attachments.Count != 3) throw new InvalidDataException("Expected four pages with three files on the last one.");
        CheckFile(report, pages[0].Attachments.Single(), "flow.csv", flow);
        CheckFile(report, pages[1].Attachments.Single(), "pressure.csv", pressure);
        CheckFile(report, pages[2].Attachments.Single(), "temperature.csv", temperature);
        var linked = pages.SelectMany(page => page.Attachments).Select(file => file.Handle).ToHashSet();
        CheckFile(report, report.ListAttachments().Single(file => !linked.Contains(file.Handle)), "procedure.txt", procedure);
        foreach (var page in pages.Take(3)) _ = Read(path, page.Number);
        foreach (var chart in Charts) _ = ReadChart(path, chart.Title);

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

    /// <summary>Recovers the readings behind one chart and checks the values printed in it, using only the PDF.</summary>
    internal static string ReadChart(string path, string title)
    {
        using var report = PdfDocument.Open(path);
        if (report.ListFigureAttachments().Where(figure => figure.Title == title).ToArray() is not [{ Attachments: [{ Relationship: "Data" } data] } chart])
            throw new InvalidDataException($"Expected one chart called {title} with one linked data file.");
        string csv = Encoding.ASCII.GetString(report.ReadAttachment(data.Handle).Span);

        var evidence = report.ReadPageEvidence().Single(page => page.Number == chart.PageNumber);
        if (evidence.Error is { } error) throw new InvalidDataException($"Could not read page {chart.PageNumber}: {error}");
        // Only the readings use 9 pt. Each stands on its own line, from the first run to the last. Also check
        // other sizes to the right of the bars, below the chart's heading, for overlapping text.
        var glyphs = evidence.Glyphs.Where(glyph => Contains(chart.Bounds, glyph.Start) && (glyph.PointSize == ReadingSize ||
            (glyph.Start.X > BarEnd && glyph.Start.Y < chart.Bounds.Top - HeadingHeight))).ToArray();
        if (glyphs.Any(glyph => glyph.PointSize != ReadingSize || glyph.RenderingMode != PdfTextRenderingMode.Fill || !glyph.HasUnicodeMapping))
            throw new InvalidDataException($"The chart {title} has hidden, overlapping or unreadable values.");
        string printed = string.Join(' ', glyphs.GroupBy(glyph => glyph.Start.Y).Select(line => string.Concat(line.Select(glyph => glyph.Unicode))));
        var rows = Rows(csv);
        if (rows.Length < 2 || rows.Any(row => row.Length < 2))
            throw new InvalidDataException("Expected a header followed by complete rows of readings.");
        string readings = string.Join(' ', rows.Skip(1).Select(row => row[1]));
        if (printed != readings)
            throw new InvalidDataException($"The chart {title} prints {printed}, but {data.DisplayName} contains {readings}.");
        return $"Page {chart.PageNumber}, {title}: {data.DisplayName}\n{csv}Printed {printed}";

        static bool Contains(PdfPageBounds area, PdfPagePoint point) =>
            point.X >= area.Left && point.X <= area.Right && point.Y >= area.Bottom && point.Y <= area.Top;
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
            "run,temperature_c" => FormattableString.Invariant($"{Sum(1) / (rows.Length - 1):F3} °C"),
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

    private static byte[] Draw(byte[] fontBytes, byte[] flow, byte[] pressure, byte[] temperature)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.RegisterFont(fontBytes);
        // Create every page first, so that a chart can link to a page that comes before or after it.
        PdfPageBuilder[] pages = [.. Enumerable.Range(1, 4).Select(_ => builder.AddPage(PageWidth, PageHeight))];
        Page(1, "Mean flow rate", "flow.csv", flow, "Run", "Volume (mL)", "Time (s)");
        Page(2, "Mean outlet pressure", "pressure.csv", pressure, "Run", "Pressure (bar)");
        Page(3, "Mean water temperature", "temperature.csv", temperature, "Run", "Temperature (°C)");
        var charts = Frame(4);
        charts.DrawText(font, 14, "Readings for each run", 36, 320);
        foreach (var (chart, csv) in Charts.Zip([flow, pressure, temperature])) DrawChart(chart, Rows(Encoding.ASCII.GetString(csv)));
        return builder.Finish();

        // The name and the page of the data stand next to each chart, because many viewers do not show the linked file.
        void DrawChart(Chart chart, string[][] rows)
        {
            double top = chart.Figure.Bounds.Top;
            charts.DrawText(font, 11, $"{chart.Title} ({chart.Unit})", 36, top - 14);
            string label = $"Data: {chart.File}, page {chart.DataPage}";
            var size = builder.MeasureText(font, 10, label);
            charts.DrawText(font, 10, label, 384 - size.Advance, top - 14);
            charts.DrawLine(384 - size.Advance, top - 16, 384, top - 16, 0.5);
            charts.LinkToPage(new PdfPageBounds(384 - size.Advance, top - 17, 384, top - 14 + size.Ascent), pages[chart.DataPage - 1]);

            // The bars start at zero and the longest one fills the space.
            var values = rows.Skip(1).Select(row => double.Parse(row[1], CultureInfo.InvariantCulture)).ToArray();
            for (int i = 0; i < values.Length; i++)
            {
                double y = top - 32 - 16 * i;
                charts.DrawText(font, 10, $"Run {rows[i + 1][0]}", 36, y);
                charts.DrawLine(BarStart, y + 3.5, BarStart + (BarEnd - BarStart) * values[i] / values.Max(), y + 3.5, 5);
                charts.DrawText(font, ReadingSize, rows[i + 1][1], 384 - builder.MeasureText(font, ReadingSize, rows[i + 1][1]).Advance, y);
            }
        }

        PdfPageBuilder Frame(int number)
        {
            var page = pages[number - 1];
            page.DrawText(font, 10, "PUMP TEST PT-07", 36, 356);
            Right(page, "8 September 2026", 384, 356, 10);
            page.DrawLine(36, 344, 384, 344, 1);
            page.DrawLine(36, 66, 384, 66, 1);
            Right(page, $"{number} / {pages.Length}", 384, 45, 10);
            return page;
        }

        void Right(PdfPageBuilder page, string text, int edge, int baseline, double size) =>
            page.DrawText(font, size, text, edge - builder.MeasureText(font, size, text).Advance, baseline);

        void Page(int number, string title, string file, byte[] content, params string[] headings)
        {
            string csv = Encoding.ASCII.GetString(content);
            var page = Frame(number);
            page.DrawText(font, 14, title, 36, 300);
            Right(page, Result(csv), ResultRight, ResultBaseline, ResultSize);
            Row(headings, 246);
            page.DrawLine(36, 236, 384, 236, 0.6);
            int y = 214;
            foreach (var row in Rows(csv).Skip(1))
            {
                Row(row, y);
                y -= 23;
            }
            page.DrawText(font, 11, $"Readings in {file}   /   Procedure in procedure.txt", 36, 104);

            void Row(string[] cells, int baseline)
            {
                page.DrawText(font, 11, cells[0], 36, baseline);
                for (int i = 1; i < cells.Length; i++) Right(page, cells[i], i == cells.Length - 1 ? 384 : 242, baseline, 11);
            }
        }
    }
}
