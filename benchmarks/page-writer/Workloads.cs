#if CANDIDATE_WRITER
extern alias candidate;
global using PdfDocumentBuilder = candidate::Blattkern.PdfDocumentBuilder;
global using PdfPageBuilder = candidate::Blattkern.PdfPageBuilder;
global using PdfFontHandle = candidate::Blattkern.PdfFontHandle;
#endif
using System.Globalization;
using Blattkern;

/// <summary>A deterministic invoice carrier and the pages on which Raitung must find its visible fields.</summary>
internal sealed record Workload(string Id, int Pages, int TextRuns, int Lines, int SellerPage, int TotalsPage,
    int OperationsPerSample, Workload.PageFactory CreatePages)
{
    internal delegate byte[] PageFactory(ReadOnlySpan<byte> fontBytes);

    private const int ActivityPages = 14, RowsPerPage = 40;
    private static readonly string[] Activities =
    [
        "Architekturberatung und Abstimmung mit dem Fachbereich",
        "Überprüfung der Schnittstellen für den Rechnungsversand",
        "Analyse der Anforderungen an das Archivsystem",
        "Entwurf der Prüfregeln für eingehende Belege",
        "Durchsicht der Testfälle und Größenabschätzung",
        "Abstimmung der Lieferobjekte mit der Projektleitung",
        "Dokumentation der Entscheidungen zur Datenhaltung",
        "Fehleranalyse im Zusammenspiel der Dienste",
    ];
    private static readonly string[] Hours = ["0,25 h", "0,50 h", "0,75 h", "1,25 h", "1,50 h"];

    // Every workload shows the eight values of pilot/fixtures/factur-x.xml that Raitung compares with the XML.
    internal static readonly Workload[] All =
    [
        new("one-page", Pages: 1, TextRuns: 12, Lines: 2, SellerPage: 1, TotalsPage: 1, OperationsPerSample: 16, OnePage),
        new("two-page", Pages: 2, TextRuns: 13, Lines: 2, SellerPage: 1, TotalsPage: 2, OperationsPerSample: 16,
            HandoffInvoice.CreatePages),
        new("sixteen-page", Pages: 2 + ActivityPages, TextRuns: 13 + ActivityPages * (4 + 3 * RowsPerPage),
            Lines: 2 + 2 * ActivityPages, SellerPage: 1, TotalsPage: 2 + ActivityPages, OperationsPerSample: 8, SixteenPages),
    ];

    /// <summary>The handoff invoice with its totals below the seller details on a single page.</summary>
    private static byte[] OnePage(ReadOnlySpan<byte> fontBytes)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(fontBytes);
        var page = document.AddPage(HandoffInvoice.Width, HandoffInvoice.Height);
        HandoffInvoice.DrawSellerPage(page, font);
        page.DrawLine(HandoffInvoice.Left, 640, HandoffInvoice.Right, 640, 0.75);
        HandoffInvoice.DrawTotals(document, page, font, 615);
        return document.Finish();
    }

    /// <summary>The handoff invoice with a 560-row activity report between the seller page and the totals page.</summary>
    private static byte[] SixteenPages(ReadOnlySpan<byte> fontBytes)
    {
        const double left = HandoffInvoice.Left, right = HandoffInvoice.Right, activityColumn = 110, size = 9;
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(fontBytes);
        HandoffInvoice.DrawSellerPage(document.AddPage(HandoffInvoice.Width, HandoffInvoice.Height), font);
        for (int sheet = 0; sheet < ActivityPages; sheet++)
        {
            var page = document.AddPage(HandoffInvoice.Width, HandoffInvoice.Height);
            page.DrawText(font, 13, string.Create(CultureInfo.InvariantCulture,
                $"Leistungsnachweis, Blatt {sheet + 1} von {ActivityPages}"), left, 790);
            page.DrawLine(left, 778, right, 778, 0.75);
            page.DrawText(font, size, "Datum", left, 762);
            page.DrawText(font, size, "Tätigkeit", activityColumn, 762);
            DrawRight(page, "Stunden", 762);
            page.DrawLine(left, 756, right, 756, 0.5);
            for (int row = 0; row < RowsPerPage; row++)
            {
                // The rows are synthetic. Their dates, case numbers and hours differ from every value in the invoice XML.
                int index = sheet * RowsPerPage + row;
                double baseline = 742 - 16 * row;
                var date = new DateOnly(2026, 9, 1).AddDays(index / 8);
                page.DrawText(font, size, date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), left, baseline);
                page.DrawText(font, size, string.Create(CultureInfo.InvariantCulture,
                    $"{Activities[index % Activities.Length]} (V-{index + 1:D4})"), activityColumn, baseline);
                DrawRight(page, Hours[index % Hours.Length], baseline);
            }
        }
        var last = document.AddPage(HandoffInvoice.Width, HandoffInvoice.Height);
        last.DrawText(font, 16, "Invoice totals", left, 790);
        last.DrawLine(left, 778, right, 778, 0.75);
        HandoffInvoice.DrawTotals(document, last, font, 750);
        return document.Finish();

        void DrawRight(PdfPageBuilder page, string text, double baseline) =>
            page.DrawText(font, size, text, right - document.MeasureText(font, size, text).Advance, baseline);
    }
}
