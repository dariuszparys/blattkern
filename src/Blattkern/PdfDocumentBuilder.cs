namespace Blattkern;

/// <summary>Builds a new PDF 1.7 document in memory. Use the document and its pages on one thread at a time.</summary>
public sealed class PdfDocumentBuilder
{
    private const int MaxPages = 256;
    private const int MaxDrawingCalls = 4096;
    private const int MaxDrawnScalars = 250_000;
    private const int MaxPageLinks = 1024; // An archival update reads each link several times under the default parsing limit.
    private const int MaxFonts = 8;
    internal const int MaxFontBytes = 8 * 1024 * 1024;
    internal const int MaxTotalFontBytes = 32 * 1024 * 1024;
    private readonly List<PdfPageBuilder> pages = [];
    private readonly List<PdfFontHandle> fonts = [];
    private int drawingCalls;
    private int drawnScalars;
    private int pageLinks;
    private int totalFontBytes;

    /// <summary>Registers a private copy of a static TrueType font for use with this document.</summary>
    public PdfFontHandle RegisterFont(ReadOnlySpan<byte> fontBytes)
    {
        if (fonts.Count == MaxFonts)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can register at most {MaxFonts} fonts.");
        if (fontBytes.Length > MaxFontBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A font can contain at most {MaxFontBytes} bytes.");
        if (fontBytes.Length > MaxTotalFontBytes - totalFontBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"Registered fonts can total at most {MaxTotalFontBytes} bytes.");

        var handle = new PdfFontHandle(TrueTypeFont.Parse(fontBytes));
        fonts.Add(handle);
        totalFontBytes += fontBytes.Length;
        return handle;
    }

    /// <summary>Measures the baseline advance, ascent and descent of a run in points, before or after creating pages.</summary>
    public PdfTextMetrics MeasureText(PdfFontHandle font, double pointSize, string text)
    {
        double size = ValidateTextArguments(font, pointSize, text);
        return font.Measure((decimal)size, text);
    }

    internal double ValidateTextArguments(PdfFontHandle font, double pointSize, string text)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        if (!fonts.Contains(font))
            throw new ArgumentException("The font belongs to another document.", nameof(font));

        return RoundGeometry(pointSize, nameof(pointSize), minimum: 0.000001);
    }

    /// <summary>Appends an unrotated page with the given dimensions in points, from 3 to 14,400 inclusive.</summary>
    public PdfPageBuilder AddPage(double width, double height)
    {
        width = RoundGeometry(width, nameof(width), minimum: 3);
        height = RoundGeometry(height, nameof(height), minimum: 3);
        if (pages.Count == MaxPages)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can contain at most {MaxPages} pages.");

        var page = new PdfPageBuilder(this, width, height);
        pages.Add(page);
        return page;
    }

    /// <summary>Returns an independently owned PDF snapshot. Further drawing can continue on any page.</summary>
    public byte[] Finish()
    {
        if (pages.Count == 0) throw new InvalidOperationException("Add at least one page before finishing the document.");
        return PdfPageWriter.Write(pages);
    }

    internal void CountDrawingCall(int scalarCount = 0)
    {
        if (drawingCalls == MaxDrawingCalls)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can contain at most {MaxDrawingCalls} drawing calls.");
        if (scalarCount > MaxDrawnScalars - drawnScalars)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can draw at most {MaxDrawnScalars} Unicode scalars.");
        drawingCalls++;
        drawnScalars += scalarCount;
    }

    internal void CountPageLink()
    {
        if (pageLinks == MaxPageLinks)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can contain at most {MaxPageLinks} links between pages.");
        pageLinks++;
    }

    internal static double RoundGeometry(double value, string parameter, double minimum = -14400)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > 14400)
            throw new ArgumentOutOfRangeException(parameter, value, "Geometry must be finite and at most 14,400 points in magnitude.");

        double rounded = Math.Round(value, 6, MidpointRounding.ToEven);
        if (rounded < minimum)
            throw new ArgumentOutOfRangeException(parameter, value, $"The rounded value must be at least {minimum} points.");
        return rounded == 0 ? 0 : rounded;
    }
}

/// <summary>A page in a new PDF. Coordinates are in points from its lower-left corner.</summary>
public sealed class PdfPageBuilder
{
    private readonly PdfDocumentBuilder document;
    private readonly List<PdfPageOperation> operations = [];
    private readonly List<PdfPageLink> links = [];

    internal PdfPageBuilder(PdfDocumentBuilder document, double width, double height)
    {
        this.document = document;
        Width = width;
        Height = height;
    }

    internal double Width { get; }
    internal double Height { get; }
    internal IReadOnlyList<PdfPageOperation> Operations => operations;
    internal IReadOnlyList<PdfPageLink> Links => links;

    /// <summary>Draws a horizontal, left-to-right run in solid black starting at the specified baseline in points.</summary>
    public void DrawText(PdfFontHandle font, double pointSize, string text, double x, double baselineY)
    {
        double size = document.ValidateTextArguments(font, pointSize, text);
        x = PdfDocumentBuilder.RoundGeometry(x, nameof(x));
        baselineY = PdfDocumentBuilder.RoundGeometry(baselineY, nameof(baselineY));
        int count = font.ValidateRun(text);
        if (count == 0) return;

        document.CountDrawingCall(count);
        operations.Add(new PdfTextRun(font, size, text, x, baselineY));
    }

    /// <summary>Draws a solid black line with flat ends and a centered stroke, clipped to the page.</summary>
    public void DrawLine(double x1, double y1, double x2, double y2, double strokeWidth)
    {
        var line = new PdfLineSegment(
            PdfDocumentBuilder.RoundGeometry(x1, nameof(x1)),
            PdfDocumentBuilder.RoundGeometry(y1, nameof(y1)),
            PdfDocumentBuilder.RoundGeometry(x2, nameof(x2)),
            PdfDocumentBuilder.RoundGeometry(y2, nameof(y2)),
            PdfDocumentBuilder.RoundGeometry(strokeWidth, nameof(strokeWidth), minimum: 0.000001));
        document.CountDrawingCall();
        operations.Add(line);
    }

    /// <summary>Makes an area of this page a link that jumps to the top of another page in the same document.</summary>
    /// <param name="area">The area to click, within this page. Nothing is drawn, so add text such as "Data: page 5".</param>
    /// <param name="target">A page from the same builder. It can come before or after this page.</param>
    /// <remarks>A document can contain up to 1,024 links. If areas overlap, viewers follow the one added last.</remarks>
    public void LinkToPage(PdfPageBounds area, PdfPageBuilder target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.document != document) throw new ArgumentException("The target page belongs to another document.", nameof(target));
        var rounded = new PdfPageBounds(
            PdfDocumentBuilder.RoundGeometry(area.Left, nameof(area)), PdfDocumentBuilder.RoundGeometry(area.Bottom, nameof(area)),
            PdfDocumentBuilder.RoundGeometry(area.Right, nameof(area)), PdfDocumentBuilder.RoundGeometry(area.Top, nameof(area)));
        if (rounded.Left < 0 || rounded.Bottom < 0 || rounded.Right > Width || rounded.Top > Height ||
            rounded.Left >= rounded.Right || rounded.Bottom >= rounded.Top)
            throw new ArgumentOutOfRangeException(nameof(area), area, "The area must not be empty and must lie within the page.");
        document.CountPageLink();
        links.Add(new PdfPageLink(rounded, target));
    }
}

internal sealed record PdfPageLink(PdfPageBounds Area, PdfPageBuilder Target);
internal abstract record PdfPageOperation;
internal sealed record PdfLineSegment(double X1, double Y1, double X2, double Y2, double StrokeWidth) : PdfPageOperation;
internal sealed record PdfTextRun(PdfFontHandle Font, double PointSize, string Text, double X, double BaselineY) : PdfPageOperation;
