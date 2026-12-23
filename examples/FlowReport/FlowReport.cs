using System.Globalization;
using System.Text;
using Blattkern;

internal static class FlowReport
{
    private static readonly DateTimeOffset Measured = new(2026, 5, 14, 9, 30, 0, TimeSpan.FromHours(2));
    private static readonly PdfA3Metadata Metadata = new()
    {
        Title = "Flow test FT-01",
        Author = "Müller & Lee",
        CreationTime = Measured.AddMinutes(5),
        ModificationTime = Measured.AddMinutes(10)
    };

    internal static void Create(string fixtures, string output)
    {
        Directory.CreateDirectory(output);
        byte[] csv = File.ReadAllBytes(Path.Combine(fixtures, "report", "flow.csv"));
        byte[] profile = File.ReadAllBytes(Path.Combine(fixtures, "report", "sRGB-v2-magic.icc"));
        byte[] pages = Draw(File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf")), csv);
        using (var ordinary = new FileStream(Path.Combine(output, "pages.pdf"), FileMode.CreateNew))
            ordinary.Write(pages);

        using var pdf = PdfDocument.Open(pages);
        using var data = new MemoryStream(csv);
        string path = Path.Combine(output, "data.pdf");
        pdf.WriteWithAttachment(DataRequest(data), path, new PdfWriteOptions
        {
            Conversion = new PdfA3ConversionOptions(profile) { Metadata = Metadata }
        });

        using var report = PdfDocument.Open(path);
        Verify(report, csv);
    }

    // Attach both files while converting the pages, so the report needs one revision and one validation.
    internal static void CreateComplete(string fixtures, string output)
    {
        Directory.CreateDirectory(output);
        byte[] csv = File.ReadAllBytes(Path.Combine(fixtures, "report", "flow.csv"));
        byte[] method = File.ReadAllBytes(Path.Combine(fixtures, "report", "method.txt"));
        byte[] profile = File.ReadAllBytes(Path.Combine(fixtures, "report", "sRGB-v2-magic.icc"));
        using var pdf = PdfDocument.Open(Draw(File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf")), csv));
        using var data = new MemoryStream(csv);
        using var supplement = new MemoryStream(method);
        string path = Path.Combine(output, "complete.pdf");
        pdf.WriteWithAttachments([DataRequest(data), MethodRequest(supplement)], path, new PdfWriteOptions
        {
            Conversion = new PdfA3ConversionOptions(profile) { Metadata = Metadata }
        });

        using var report = PdfDocument.Open(path);
        Verify(report, csv, method);
    }

    private static PdfAttachmentRequest DataRequest(Stream content) => new("flow.csv", "text/csv", content, content.Length)
    {
        Relationship = "Data", ModificationTime = Measured
    };

    private static PdfAttachmentRequest MethodRequest(Stream content) => new("method.txt", "text/plain", content, content.Length)
    {
        Relationship = "Supplement", ModificationTime = new DateTimeOffset(2026, 4, 1, 8, 0, 0, TimeSpan.Zero)
    };

    // Only use IsPdfA3 on a carrier that has already passed independent validation.
    internal static void Append(string fixtures, string output)
    {
        byte[] csv = File.ReadAllBytes(Path.Combine(fixtures, "report", "flow.csv"));
        byte[] method = File.ReadAllBytes(Path.Combine(fixtures, "report", "method.txt"));
        using var report = PdfDocument.Open(Path.Combine(output, "data.pdf"));
        Verify(report, csv);
        using var supplement = new MemoryStream(method);
        string path = Path.Combine(output, "report.pdf");
        report.WriteWithAttachment(MethodRequest(supplement), path, new PdfWriteOptions { IsPdfA3 = true });

        using var final = PdfDocument.Open(path);
        Verify(final, csv, method);
    }

    private static void Verify(PdfDocument pdf, byte[] csv, byte[]? method = null)
    {
        using var packet = new MemoryStream();
        if (!pdf.TryCopyCatalogXmpTo(packet) || !packet.ToArray().AsSpan().SequenceEqual(Metadata.CreateXmp()))
            throw new InvalidDataException("Unexpected report XMP.");
        var files = pdf.ListAttachments();
        if (files.Count != (method is null ? 1 : 2)) throw new InvalidDataException("Unexpected attachment count.");
        Check("flow.csv", "text/csv", "Data", csv);
        if (method is not null) Check("method.txt", "text/plain", "Supplement", method);

        void Check(string name, string mediaType, string role, byte[] expected)
        {
            var file = files.Single(f => f.DisplayName == name);
            if (file.Relationship != role || file.MediaType != mediaType ||
                file.Sources != (PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf) ||
                !pdf.ReadAttachment(file.Handle).Span.SequenceEqual(expected))
                throw new InvalidDataException($"Could not recover {name} with its declared role and content.");
        }
    }

    private static byte[] Draw(byte[] fontBytes, byte[] csv)
    {
        // This fixture has a header and three rows of unquoted integers.
        var runs = Encoding.ASCII.GetString(csv).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1).Select(line => line.Split(',')).ToArray();
        int volume = runs.Sum(row => int.Parse(row[1], CultureInfo.InvariantCulture));
        int seconds = runs.Sum(row => int.Parse(row[2], CultureInfo.InvariantCulture));
        decimal flow = volume * 60m / (seconds * 1000m);

        var builder = new PdfDocumentBuilder();
        var font = builder.RegisterFont(fontBytes);
        var page = builder.AddPage(420, 510);
        page.DrawText(font, 10, "MEASUREMENT REPORT", 36, 466);
        Right("14 May 2026", 384, 466, 10);
        page.DrawLine(36, 454, 384, 454, 1);
        page.DrawText(font, 23, Metadata.Title!, 36, 410);
        page.DrawText(font, 11, "Mean flow rate", 36, 366);
        Right(FormattableString.Invariant($"{flow:F3} L/min"), 384, 363, 22);
        Row("Run", "Volume (mL)", "Time (s)", 305);
        page.DrawLine(36, 294, 384, 294, 0.6);
        int y = 272;
        foreach (var run in runs)
        {
            Row(run[0], run[1], run[2], y);
            y -= 23;
        }
        page.DrawLine(36, 211, 384, 211, 0.6);
        Row("Total", volume.ToString(CultureInfo.InvariantCulture), seconds.ToString(CultureInfo.InvariantCulture), 189);
        page.DrawText(font, 11, "Flow = total volume / total time × 60 / 1000", 36, 135);
        page.DrawText(font, 11, "Measurements in flow.csv   /   Procedure FT-01", 36, 114);
        page.DrawLine(36, 66, 384, 66, 1);
        page.DrawText(font, 10, Metadata.Author!, 36, 45);
        Right("1 / 1", 384, 45, 10);
        return builder.Finish();

        void Row(string run, string ml, string time, int baseline)
        {
            page.DrawText(font, 11, run, 36, baseline);
            Right(ml, 242, baseline, 11);
            Right(time, 384, baseline, 11);
        }

        void Right(string text, int edge, int baseline, int size) =>
            page.DrawText(font, size, text, edge - builder.MeasureText(font, size, text).Advance, baseline);
    }
}
